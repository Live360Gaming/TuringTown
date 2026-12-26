using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

// The bots: writing their cards, seeming to pick, and what each is told. How they chat is in TuringTownEngine.BotChat.cs.
public sealed partial class TuringTownEngine
{
    /// <summary>How often a bot asks its agent for a card before the scripted one is used.</summary>
    private const int CardAttempts = 2;

    // Guarded by _gate: what the humans wrote (for the style numbers), each bot's own cards and chat lines, and the rounds
    // as the room saw them.
    private readonly List<string> _humanTexts = [];
    private readonly Dictionary<Guid, List<OwnAnswer>> _ownAnswers = [];
    private readonly Dictionary<Guid, List<string>> _ownLines = [];

    // Guarded by _gate: each bot's card this round before BotTyping put a slip in it, and every such card so far. The checks
    // for a near copy compare these: a typo would hide one.
    private readonly Dictionary<Guid, string> _plainCards = [];
    private readonly List<string> _plainShown = [];
    private readonly List<RoundOutcome> _history = [];

    private IReadOnlyList<PlayerSeat> BotSeats() => _room.GetSeats().Where(s => s.IsBot).ToArray();

    /// <summary>This round's human answers. Call with the gate held.</summary>
    private string[] HumanAnswers()
    {
        HashSet<Guid> bots = BotSeats().Select(b => b.Id).ToHashSet();
        return _answers.Where(a => !bots.Contains(a.Key)).Select(a => a.Value).ToArray();
    }

    /// <summary>Everyone's answers this round but this seat's. Call with the gate held.</summary>
    private string[] OthersAnswers(Guid seat) => _answers.Where(a => a.Key != seat).Select(a => a.Value).ToArray();

    /// <summary>As <see cref="OthersAnswers"/>, with the bots' cards as they were before any typing slip. Call with the gate held.</summary>
    private string[] OthersPlain(Guid seat) =>
        _answers.Where(a => a.Key != seat).Select(a => _plainCards.GetValueOrDefault(a.Key, a.Value)).ToArray();

    /// <summary>How the humans in this game write. Call with the gate held.</summary>
    private StyleProfile RoomStyle() => StyleProfile.From(_humanTexts.Concat(_writing ? HumanAnswers() : []));

    /// <summary>
    /// A bot writes once half the humans have (so it can fit in with them), or when time is getting short, after a pause
    /// that ends as soon as the last human is done. The bots take turns (see <see cref="WaitForOtherBotAsync"/>).
    /// </summary>
    private async Task BotWriteAsync(PlayerSeat bot, int round, TimeSpan duration, CancellationToken ct)
    {
        TaskCompletionSource written = GameClock.NewSignal();
        try
        {
            await WriteCardAsync(bot, round, duration, written.Task, ct);
        }
        finally
        {
            // Whatever came of it, the next bot's turn has come.
            written.TrySetResult();
        }
    }

    private async Task WriteCardAsync(PlayerSeat bot, int round, TimeSpan duration, Task written, CancellationToken ct)
    {
        try
        {
            Task half = _halfWritten.Task, all = _allWritten.Task;
            await _clock.WaitAsync(duration - TimeSpan.FromMilliseconds(_opt.BotAnswerLatestMs), half, ct);
            // The pause never eats into the time a bot needs to write: its agent may take most of BotAnswerLatestMs.
            TimeSpan pause = GameClock.RandomDelay(_opt.BotAnswerMinDelayMs, _opt.BotAnswerMaxDelayMs, _random);
            TimeSpan spare = (TimeLeft(TuringTownStages.Writing) ?? TimeSpan.Zero) - TimeSpan.FromMilliseconds(_opt.BotAnswerLatestMs);
            await _clock.WaitAsync(spare < pause ? spare : pause, all, ct);

            await WaitForOtherBotAsync(written, ct);

            string? writeLike = null;
            List<string> refused = [];
            for (int attempt = 0; attempt < CardAttempts; attempt++)
            {
                AnswerRequest request;
                lock (_gate)
                {
                    writeLike ??= PickWriteLike(round);
                    // Everyone's answers so far, another bot's among them and not marked: two bots that cannot see each
                    // other's cards write the same one.
                    request = new AnswerRequest(_room.ContentPolicy, _prompt, OthersAnswers(bot.Id), _opt.AnswerMaxLength, BuildContext(bot, round))
                    {
                        WriteLike = writeLike,
                        Refused = refused.ToArray()
                    };
                }

                string? card = await _agent.WriteAnswerAsync(request, ct);
                await _clock.WhenRunning(ct);
                if (await UsableCardAsync(card, bot.Id, ct) is { } usable)
                {
                    lock (_gate)
                    {
                        if (!_writing) return;
                        (_plainCards[bot.Id], _answers[bot.Id]) = usable;
                    }
                    await UpdateProgressAsync();
                    return;
                }
                if (card is not null) refused.Add(card);
            }
        }
        catch (OperationCanceledException)
        {
            // Time is up; a scripted card fills in.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot could not write its card", _room.Code);
        }

        // The agent gave nothing usable. Answer now rather than keep the room waiting for the clock.
        if (!ct.IsCancellationRequested) await StoreScriptedCardAsync(bot, stillWriting: true);
    }

    /// <summary>The longest a bot waits for the one before it to finish its card.</summary>
    private static readonly TimeSpan OtherBotWait = TimeSpan.FromSeconds(5);

    // Guarded by _gate: completes when the last bot to take its turn has written.
    private Task _lastBotWritten = Task.CompletedTask;

    // Guarded by _gate: the human answers this round's bots were told to write like, so that two bots do not copy one form.
    private readonly List<string> _writeLikes = [];
    private int _writeLikesRound;

    /// <summary>
    /// Bots write one after another, so that the second one sees the first one's card. The wait is short, and shorter still
    /// when time is: at least two thirds of <see cref="TuringTownOptions.BotAnswerLatestMs"/> stays for the bot's own call,
    /// and a bot whose turn does not come writes without having seen the other card.
    /// </summary>
    private async Task WaitForOtherBotAsync(Task mine, CancellationToken ct)
    {
        Task before;
        lock (_gate)
        {
            before = _lastBotWritten;
            _lastBotWritten = mine;
        }

        await _clock.WaitAsync(OtherBotWaitFor(TimeLeft(TuringTownStages.Writing), _opt.BotAnswerLatestMs), before, ct);
    }

    /// <summary>How long a bot may wait for another one's card with <paramref name="left"/> of the writing time to go.</summary>
    internal static TimeSpan OtherBotWaitFor(TimeSpan? left, int answerLatestMs)
    {
        TimeSpan spare = (left ?? TimeSpan.Zero) - TimeSpan.FromMilliseconds(answerLatestMs * 2 / 3.0);
        return spare <= TimeSpan.Zero ? TimeSpan.Zero : spare < OtherBotWait ? spare : OtherBotWait;
    }

    /// <summary>A human's answer for a bot to take the form of, not one another bot already has, or null. Call with the gate held.</summary>
    private string? PickWriteLike(int round)
    {
        if (_writeLikesRound != round)
        {
            _writeLikesRound = round;
            _writeLikes.Clear();
        }

        string[] answers = HumanAnswers();
        string[] free = answers.Except(_writeLikes).ToArray();
        if (answers.Length == 0) return null;
        string pick = _random.Pick(free.Length > 0 ? free : answers);
        _writeLikes.Add(pick);
        return pick;
    }

    /// <summary>
    /// The bot's card, checked like a human's and not a near copy of another card, or null: as it was written, and as it goes
    /// up, which now and then has a typing slip in it.
    /// </summary>
    private async Task<(string Plain, string Typed)?> UsableCardAsync(string? text, Guid bot, CancellationToken ct)
    {
        if (text is null || ChatFilter.Check(PromptText.NormalizeDashes(text), _opt.AnswerMaxLength, out string clean) != ChatCheck.Ok) return null;
        string[] others;
        StyleProfile style;
        lock (_gate)
        {
            others = OthersPlain(bot);
            style = RoomStyle();
        }
        if (NearCopy.IsNearCopy(clean, others)) return null;
        string typed = BotTyping.Type(clean, new BotKey(_gameId, bot), style, _opt.BotCardTypoPercent, _opt.AnswerMaxLength, _random, Aliases());
        return await _contentFilter.IsAllowedAsync(typed, _room.ContentPolicy, ct) ? (clean, typed) : null;
    }

    /// <summary>Everyone's alias: a bot never mistypes one.</summary>
    private string[] Aliases() => _room.GetSeats().Select(s => s.Alias).ToArray();

    /// <summary>
    /// After the writing: every bot ends up with a card that is not a near copy of another one (a human may have written the
    /// same thing after it did), and remembers it. When there is no hand-written answer to the prompt, a bot keeps a card a
    /// human matched: the room can only guess between twins, and "idk" would be the easier pick.
    /// </summary>
    private async Task FillInBotCardsAsync(string prompt, int round)
    {
        foreach (PlayerSeat bot in WritingBots(round))
        {
            bool fine;
            lock (_gate)
            {
                string[] others = OthersPlain(bot.Id);
                if (!TownPrompts.Knows(prompt)) others = others.Except(HumanAnswers()).ToArray();
                fine = _answers.TryGetValue(bot.Id, out string? card) && !NearCopy.IsNearCopy(_plainCards.GetValueOrDefault(bot.Id, card), others);
            }
            if (!fine) await StoreScriptedCardAsync(bot, stillWriting: false);

            lock (_gate)
            {
                if (!_ownAnswers.TryGetValue(bot.Id, out List<OwnAnswer>? mine)) _ownAnswers[bot.Id] = mine = [];
                mine.Add(new OwnAnswer(prompt, _answers[bot.Id]));
                _plainShown.Add(_plainCards.GetValueOrDefault(bot.Id, _answers[bot.Id]));
            }
        }
    }

    private async Task StoreScriptedCardAsync(PlayerSeat bot, bool stillWriting)
    {
        AiFallback.Count("answer_scripted");
        string prompt;
        string[] others;
        string[] shown;
        lock (_gate)
        {
            prompt = _prompt;
            others = OthersPlain(bot.Id);
            // The room has seen these turned over as the AI's: one that came back would give the bot away.
            shown = _plainShown.ToArray();
        }

        (string Plain, string Typed) card = ("", "");
        for (int attempt = 0; attempt < 4; attempt++)
        {
            string scripted = TownPrompts.ScriptedAnswer(prompt, others, bot.Id, _random, shown);
            card = (scripted, scripted);
            if (await UsableCardAsync(scripted, bot.Id, _cts.Token) is { } usable)
            {
                card = usable;
                break;
            }
        }

        // If every try was refused the last one is used all the same: it is hand-written and family safe, and a round
        // without the AI's card has no answer.
        lock (_gate)
        {
            if (stillWriting && !_writing) return;
            (_plainCards[bot.Id], _answers[bot.Id]) = card;
        }
        if (stillWriting) await UpdateProgressAsync();
    }

    /// <summary>A bot seems to pick a card: it only moves the count on the screen, and no card gets a point for it.</summary>
    private async Task BotPickAsync(PlayerSeat bot, TimeSpan duration, CancellationToken ct)
    {
        try
        {
            await _clock.Delay(GameClock.BotDelay(_opt.BotPickMinDelayMs, _opt.BotPickMaxDelayMs, duration, _random), ct);
            lock (_gate)
                _botsPicked.Add(bot.Id);
            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The Lineup ended first.
        }
    }

    /// <summary>
    /// Everything one bot is allowed to know. Call with the gate held. It carries the bot's own cards and lines and what the
    /// Reveal showed everyone: <b>never</b> a role or an author for anyone else, nor how many bots there are.
    /// </summary>
    private BotContext BuildContext(PlayerSeat bot, int round) => new(
        new BotKey(_gameId, bot.Id),
        bot.Alias,
        round,
        _room.GetSeats().Where(s => s.Id != bot.Id).Select(s => s.Alias).ToArray(),
        _history.ToArray(),
        _ownAnswers.GetValueOrDefault(bot.Id, []).ToArray(),
        _ownLines.GetValueOrDefault(bot.Id, []).TakeLast(_opt.BotOwnLinesContext).Select(t => new ChatLine(bot.Alias, t)).ToArray(),
        RoomStyle(),
        _opt.ChatMaxLength)
    {
        Night = _night?.Snapshot()
    };
}
