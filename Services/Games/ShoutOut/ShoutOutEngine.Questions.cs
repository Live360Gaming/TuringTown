using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

// A question: read aloud, put up, buzzed and answered, then its answer shown.
public sealed partial class ShoutOutEngine
{
    /// <summary>The question read aloud, or null (no speech service, or it failed): the words are then only shown.</summary>
    private async Task<SpeechClip?> ReadAloudAsync(TriviaQuestion question)
    {
        try
        {
            return await _speech.SpeakAsync(question.Text, _cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: a question could not be read aloud", _room.Code);
            return null;
        }
    }

    /// <summary>
    /// How long to read the question before buzzing opens: the clip and a breath when it is read aloud (within
    /// <see cref="ShoutOutOptions.MaxReadSeconds"/>), otherwise <see cref="ShoutOutOptions.ReadSeconds"/>.
    /// </summary>
    internal static TimeSpan ReadTime(SpeechClip? clip, ShoutOutOptions opt) => clip is null
        ? TimeSpan.FromSeconds(opt.ReadSeconds)
        : TimeSpan.FromMilliseconds(Math.Clamp(clip.DurationMs + opt.AfterReadingMs, opt.ReadSeconds * 1000, opt.MaxReadSeconds * 1000));

    private async Task RunQuestionAsync(int index, int count, TriviaQuestion question, bool doubled, Task<SpeechClip?> reading)
    {
        // A clip still being made gets a moment; after that the question goes up unread rather than keeping the room waiting.
        if (!reading.IsCompleted) await Task.WhenAny(reading, _clock.Delay(TimeSpan.FromMilliseconds(_opt.ReadWaitMs), _cts.Token));
        SpeechClip? clip = reading.IsCompletedSuccessfully ? reading.Result : null;
        TriviaOption[] options = question.Options.Select((o, i) => new TriviaOption(((char)('a' + i)).ToString(), o)).ToArray();
        string correctId = options[question.Correct].Id;
        string category;
        lock (_gate)
            category = _offered.FirstOrDefault(c => c.Id == question.CategoryId).Name ?? TriviaCategories.NameOf(question.CategoryId);
        int value = _opt.CorrectPoints * (doubled ? 2 : 1);
        List<TriviaAttempt> attempts = [];
        Dictionary<Guid, ShoutOutBotPolicy.BuzzPlan> plans = [];

        lock (_gate)
        {
            _out.Clear();
            _lockedUntil.Clear();
            _options = options;
        }

        bool first = true;
        while (true)
        {
            // ---- open for buzzing (after a moment to read the first time, and to get ready each time it reopens)
            TimeSpan read = first ? ReadTime(clip, _opt) : TimeSpan.FromMilliseconds(_opt.RebuzzDelayMs);
            TimeSpan open = TimeSpan.FromSeconds(first ? _opt.BuzzSeconds : _opt.RebuzzSeconds);
            // In game time, which a pause holds; the screens get the real moment.
            DateTimeOffset opensAt = _clock.GameNow + read;
            long opensAtMs = _clock.EndsAt(read);
            Guid[] outNow;
            lock (_gate)
            {
                _phase = Phase.Open;
                _buzzOpensAt = opensAt;
                _buzzer = null;
                _answer = null;
                _signal.Reset();
                outNow = _out.ToArray();
            }

            await _stages.EnterAsync(ShoutOutStages.Question, index + 1, attempts.Count, read + open,
                new TriviaQuestionData(index, count, doubled, category, question.Text, options, opensAtMs, outNow)
                {
                    // Read aloud once, as the question first goes up.
                    Speech = first ? clip?.Id : null,
                    FreezeMs = _opt.EarlyBuzzLockoutMs
                });

            await _clock.RunStageAsync(read + open, _signal.Task,
                ct => _room.GetSeats().Where(s => s.IsBot && !outNow.Contains(s.Id)).Select(s => BotBuzzAsync(s.Id, question, opensAt, plans, ct)));

            Guid? buzzer;
            lock (_gate)
            {
                buzzer = _buzzer;
                if (buzzer is null) _phase = Phase.None;
            }
            if (buzzer is not { } who) break;

            // ---- the buzzer answers
            PlayerSeat seat = _room.TryGetSeat(who, out PlayerSeat s0) ? s0 : default;
            TimeSpan answerTime = TimeSpan.FromSeconds(_opt.AnswerSeconds);
            await _stages.EnterAsync(ShoutOutStages.Buzzed, index + 1, attempts.Count, answerTime,
                new TriviaQuestionData(index, count, doubled, category, question.Text, options, opensAtMs, outNow, who, seat.Alias));

            await _clock.RunStageAsync(answerTime, _signal.Task, ct => seat.IsBot
                ? [BotAnswerAsync(who, question, options, plans.GetValueOrDefault(who), answerTime, ct)]
                : []);

            string? picked;
            lock (_gate)
            {
                picked = _answer;
                _phase = Phase.None;
            }

            bool right = picked == correctId;
            int points = right ? value : -_opt.WrongPoints;
            AddPoints(who, points);
            attempts.Add(new TriviaAttempt(who, seat.Alias ?? "", picked, right, points));
            if (right)
                lock (_gate) _right.Add(who);
            if (right) break;

            bool anyoneLeft;
            lock (_gate)
            {
                _out.Add(who);
                anyoneLeft = _room.GetSeats().Any(p => !_out.Contains(p.Id) && (p.IsBot || p.Connected));
            }
            if (!anyoneLeft) break;
            first = false;
        }

        lock (_gate)
        {
            _phase = Phase.None;
            if (!attempts.Any(a => a.Correct)) _stumpers.Add((question.Text, options[question.Correct].Text, attempts.Count));
        }
        TimeSpan show = TimeSpan.FromSeconds(_opt.RevealSeconds);
        await _stages.EnterAsync(ShoutOutStages.AnswerReveal, index + 1, 0, show,
            new AnswerRevealData(index, count, category, question.Text, options, correctId, attempts, Standings().Take(3).ToArray()));
        await _clock.WaitAsync(show);
    }

    /// <summary>Buzzes in. The first buzz while buzzing is open wins; one before it opens freezes the player until a moment after it does.</summary>
    private bool TryBuzz(Guid playerId, out string? error)
    {
        DateTimeOffset now = _clock.GameNow;
        TaskCompletionSource signal;
        bool paced, byBot;
        double botShare;
        lock (_gate)
        {
            error = null;
            if (_buzzer is not null) error = "Someone beat you to it!";
            else if (_phase != Phase.Open || _room.State.Stage != ShoutOutStages.Question) error = "Buzzing is closed.";
            else if (_out.Contains(playerId)) error = "You already had a go at this one.";
            else if (now < _buzzOpensAt)
            {
                // From the opening, not from the press: mashing would otherwise beat everyone who waits for it.
                _lockedUntil[playerId] = _buzzOpensAt.AddMilliseconds(_opt.EarlyBuzzLockoutMs);
                error = "Too early! You're frozen for a moment.";
            }
            else if (_lockedUntil.TryGetValue(playerId, out DateTimeOffset until) && now < until) error = "Too early! You're frozen for a moment.";
            if (error is not null) return false;

            _buzzer = playerId;
            _phase = Phase.Buzzed;
            signal = _signal.Reset();
            // The bots keep to their fair part of the buzzes. A question with someone frozen says nothing about it.
            PlayerSeat[] able = [.. _room.GetSeats().Where(p => !_out.Contains(p.Id) && (p.IsBot || p.Connected))];
            byBot = able.Any(p => p.Id == playerId && p.IsBot);
            botShare = able.Length == 0 ? 0 : (double)able.Count(p => p.IsBot) / able.Length;
            paced = able.Length > 0 && _lockedUntil.Count == 0;
        }

        if (paced) _bots.RecordBuzz(byBot, botShare);
        signal.TrySetResult();
        return true;
    }

    private bool TryAnswer(Guid playerId, string? optionId, out string? error)
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            error = null;
            if (_phase != Phase.Buzzed || _room.State.Stage != ShoutOutStages.Buzzed || _answer is not null) error = "It is not your turn to answer.";
            else if (_buzzer != playerId) error = "Someone else buzzed in first.";
            else if (optionId is null || _options.All(o => o.Id != optionId)) error = "Pick one of the answers.";
            if (error is not null) return false;

            _answer = optionId;
            signal = _signal.Current;
        }

        signal.TrySetResult();
        return true;
    }
}
