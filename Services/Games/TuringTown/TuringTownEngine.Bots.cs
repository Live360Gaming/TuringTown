using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// The bots: the onboarding form (written by the question generator, answered by the bots), their personas, and how
// they chat, type, wait their turn and vote, paced like people on phones.
public sealed partial class TuringTownEngine
{
    private IReadOnlyList<PlayerSeat> BotSeats() => _room.GetSeats().Where(s => s.IsBot && s.Alive).ToArray();

    private async Task<IReadOnlyList<OnboardingQuestion>> GenerateQuestionsAsync()
    {
        ContentPolicy policy = _room.ContentPolicy;
        try
        {
            IReadOnlyList<OnboardingQuestion> questions =
                await _questionGenerator.GenerateAsync(new QuestionRequest(policy, _opt.Mix), _cts.Token);

            string? problem = QuestionValidator.Problem(questions, policy, _opt.Mix);
            if (problem is null && !await QuestionsAllowedAsync(questions, policy, _cts.Token))
                problem = "blocked by the content filter";
            if (problem is null)
            {
                problem = "a mature room got no mature question and no built-in replacement passed";
                if (policy.FamilyFriendly || questions.Count == 0 || questions.Any(q => q.Mature))
                    return questions;

                OnboardingQuestion[] adjusted = questions.ToArray();
                using CancellationTokenSource toneSearch = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                toneSearch.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    Dictionary<string, bool> checkedTexts = [];
                    for (int i = 0; i < adjusted.Length; i++)
                    {
                        // An era question keeps its place: a plain single choice in its stead would break the mix.
                        if (adjusted[i].IsEra) continue;
                        foreach (OnboardingQuestion candidate in ScriptedBotAgent.QuestionCandidates(policy, adjusted[i].Kind, matureOnly: true))
                        {
                            OnboardingQuestion replacement = candidate with { Id = adjusted[i].Id };
                            if (!QuestionValidator.IsValid([replacement], policy, 1) || !await QuestionsAllowedAsync([replacement], policy, toneSearch.Token, checkedTexts)) continue;
                            adjusted[i] = replacement;
                            AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "question_tone"));
                            return adjusted;
                        }
                    }
                }
                catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
            }
            AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "validation"));
            _logger.LogWarning("Room {Room}: the generated onboarding questions failed validation ({Problem}), using the built-in ones", _room.Code, problem);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "error"));
            _logger.LogWarning(ex, "Room {Room}: could not get onboarding questions from the agent, using the built-in ones", _room.Code);
        }

        AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "question_validation"));
        QuestionKind?[] matureKinds = policy.FamilyFriendly || _opt.Mix.Total == 0
            ? [null]
            : new[] { (QuestionKind.Text, _opt.Mix.Text), (QuestionKind.SingleChoice, _opt.Mix.SingleChoice), (QuestionKind.MultiChoice, _opt.Mix.MultiChoice) }
                .Where(x => x.Item2 > 0).Select(x => (QuestionKind?)x.Item1).ToArray();
        using CancellationTokenSource search = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        search.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Dictionary<string, bool> checkedTexts = [];
                foreach (QuestionKind? matureKind in matureKinds)
                {
                    IReadOnlyList<OnboardingQuestion>? fallback = await BuiltInFormAsync(policy, matureKind, search.Token, checkedTexts);
                    if (fallback is not null) return fallback;
                }
            }
        }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
        AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "exhausted"));
        throw new ContentUnavailableException();
    }

    private async Task<IReadOnlyList<OnboardingQuestion>?> BuiltInFormAsync(
        ContentPolicy policy, QuestionKind? matureKind, CancellationToken ct, Dictionary<string, bool> checkedTexts)
    {
        List<OnboardingQuestion> result = [];
        foreach ((QuestionKind kind, int count) in new[]
                 {
                     (QuestionKind.Text, _opt.Mix.Text),
                     (QuestionKind.SingleChoice, _opt.Mix.SingleChoice),
                     (QuestionKind.MultiChoice, _opt.Mix.MultiChoice)
                 })
        {
            if (count <= 0) continue;
            List<OnboardingQuestion> accepted = [];
            IReadOnlyList<OnboardingQuestion> candidates = ScriptedBotAgent.QuestionCandidates(policy, kind, kind == matureKind);
            foreach (OnboardingQuestion candidate in candidates)
            {
                OnboardingQuestion question = candidate with { Id = "candidate" };
                if (QuestionValidator.IsValid([question], policy, 1) && await QuestionsAllowedAsync([question], policy, ct, checkedTexts))
                    accepted.Add(question);
                if (accepted.Count >= count) break;
            }

            if (accepted.Count == 0) return null;
            for (int i = 0; i < count; i++) result.Add(accepted[i % accepted.Count]);
        }

        List<OnboardingQuestion> eras = [];
        if (_opt.Mix.Era > 0)
        {
            foreach (OnboardingQuestion candidate in ScriptedBotAgent.EraCandidates())
            {
                OnboardingQuestion question = candidate with { Id = "candidate" };
                if (QuestionValidator.IsValid([question], policy, 1) && await QuestionsAllowedAsync([question], policy, ct, checkedTexts))
                    eras.Add(question);
                if (eras.Count >= _opt.Mix.Era) break;
            }
            if (eras.Count == 0) return null;
            for (int i = 0; i < _opt.Mix.Era; i++) result.Add(eras[i % eras.Count]);
        }

        OnboardingQuestion[] form = result.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue))
            .Select((q, i) => q with { Id = $"q{i + 1}" }).ToArray();
        return QuestionValidator.IsValid(form, policy, _opt.Mix) ? form : null;
    }

    /// <summary>
    /// Generated text is shown to every player, so it passes the same content filter as chat.
    /// </summary>
    private async Task<bool> QuestionsAllowedAsync(
        IReadOnlyList<OnboardingQuestion> questions, ContentPolicy policy, CancellationToken ct, Dictionary<string, bool>? checkedTexts = null)
    {
        async Task<bool> Allowed(string text)
        {
            ct.ThrowIfCancellationRequested();
            if (checkedTexts is not null && checkedTexts.TryGetValue(text, out bool cached)) return cached;
            bool allowed = await _contentFilter.IsAllowedAsync(text, policy, ct);
            if (checkedTexts is not null) checkedTexts[text] = allowed;
            return allowed;
        }

        foreach (OnboardingQuestion q in questions)
        {
            if (!await Allowed(q.Text)) return false;
            foreach (QuestionOption option in q.Options)
                if (!await Allowed(option.Text)) return false;
        }
        return true;
    }

    private async Task BotOnboardingAsync(IReadOnlyList<OnboardingQuestion> questions)
    {
        // What the humans answered, with no ids or names: free text for style, option ids for what they pick.
        OnboardingAnswer[] samples;
        lock (_gate)
        {
            samples = _answers.Values.SelectMany(a => a).ToArray();
            _style = StyleProfile.From(questions, samples);
            // A later game of the night (Shout Out) pitches its trivia at the room's decades.
            if (_style.Eras.Count > 0) _night?.Set(NightFacts.RoomEras, _style.Eras.ToArray());
        }

        await Task.WhenAll(BotSeats().Select(async bot =>
        {
            try
            {
                BotContext context;
                lock (_gate)
                    context = BuildContext(bot, 0);

                IReadOnlyList<OnboardingAnswer> given;
                try
                {
                    given = await _agent.AnswerOnboardingAsync(
                        new OnboardingAnswerRequest(bot.Alias, _room.ContentPolicy, questions, samples, context), _cts.Token);
                }
                catch (Exception ex) when (!_cts.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Room {Room}: a bot's onboarding agent failed, using scripted answers", _room.Code);
                    AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "onboarding"));
                    given = questions.Select(q => ScriptedBotAgent.ScriptedAnswer(q, samples, bot.Id)).ToArray();
                }

                // The same checks as for a human. An invalid answer is replaced, so a bot always has a full persona.
                // A near-copy of a human's answer is replaced too: if it came up in chat, twins would stand out.
                OnboardingAnswer[] answers = new OnboardingAnswer[questions.Count];
                for (int i = 0; i < answers.Length; i++)
                {
                    string id = questions[i].Id;
                    IEnumerable<string?> humanTexts = samples.Where(a => a.QuestionId == id).Select(a => a.Text);
                    OnboardingAnswer? answer = given?.FirstOrDefault(a => a?.QuestionId == id);
                    if (answer?.Text is { } authored)
                        answer = answer with { Text = PromptText.NormalizeDashes(authored) };
                    bool ok = OnboardingAnswerValidator.ValidateOne(questions[i], i + 1, answer, _opt.AnswerMaxLength, out OnboardingAnswer cleaned) is null
                              && !OnboardingAnswerValidator.IsNearCopy(cleaned.Text, humanTexts)
                              && (cleaned.Text is not { Length: > 0 } text || await _contentFilter.IsAllowedAsync(text, _room.ContentPolicy, _cts.Token));

                    if (ok)
                    {
                        answers[i] = cleaned;
                        continue;
                    }

                    AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "onboarding_validation"));
                    bool found = false;
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        OnboardingAnswer replacement = ScriptedBotAgent.ScriptedAnswer(questions[i], samples, bot.Id);
                        if (replacement.Text is { } fallbackText)
                            replacement = replacement with { Text = PromptText.NormalizeDashes(fallbackText) };
                        if (OnboardingAnswerValidator.ValidateOne(questions[i], i + 1, replacement, _opt.AnswerMaxLength, out cleaned) is not null
                            || OnboardingAnswerValidator.IsNearCopy(cleaned.Text, humanTexts)
                            || (cleaned.Text is { Length: > 0 } checkedText && !await _contentFilter.IsAllowedAsync(checkedText, _room.ContentPolicy, _cts.Token)))
                            continue;
                        answers[i] = cleaned;
                        found = true;
                        break;
                    }
                    if (!found) throw new ContentUnavailableException();
                }

                lock (_gate)
                {
                    _personas[bot.Id] = ToPersona(questions, answers);
                    _botAnswers[bot.Id] = answers;
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                throw;
            }
            catch (ContentUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Room {Room}: a bot could not answer the onboarding form", _room.Code);
                throw new ContentUnavailableException();
            }
        }));
    }

    /// <summary>
    /// A bot's own answers written out with the question and the chosen option texts, for its prompt.
    /// </summary>
    private static PersonaAnswer[] ToPersona(IReadOnlyList<OnboardingQuestion> questions, IReadOnlyList<OnboardingAnswer> answers) =>
        questions.Select(q =>
        {
            OnboardingAnswer? a = answers.FirstOrDefault(x => x.QuestionId == q.Id);
            return q.Kind == QuestionKind.Text
                ? new PersonaAnswer(q.Text, q.Kind, a?.Text ?? "", [])
                : new PersonaAnswer(q.Text, q.Kind, null, q.Options.Where(o => a?.OptionIds?.Contains(o.Id) == true).Select(o => o.Text).ToArray())
                {
                    Era = q.EraOf(a?.OptionIds)
                };
        }).ToArray();

    /// <summary>
    /// The persona as one line of text.
    /// </summary>
    private static string PersonaText(IReadOnlyList<PersonaAnswer> persona) =>
        string.Join(" | ", persona
            .Select(p => p.Kind == QuestionKind.Text ? p.Text ?? "" : string.Join(", ", p.ChosenOptions))
            .Where(v => v.Length > 0));

    /// <summary>
    /// Everything one bot is allowed to know. Call with the gate held. It carries the bot's own persona and lines and
    /// what the Reveal showed everyone: <b>never</b> a role for any other player, nor how many bots there are.
    /// </summary>
    private BotContext BuildContext(PlayerSeat bot, int round)
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        ChatLine[] own = _ownLines.TryGetValue(bot.Id, out List<string>? lines)
            ? lines.TakeLast(_opt.BotOwnLinesContext).Select(t => new ChatLine(bot.Alias, t)).ToArray()
            : [];

        return new BotContext(
            new BotKey(_gameId, bot.Id),
            bot.Alias,
            _personas.GetValueOrDefault(bot.Id, []),
            round,
            seats.Where(s => s.Alive && s.Id != bot.Id).Select(s => s.Alias).ToArray(),
            _history.ToArray(),
            own,
            // Round 0 is the bot's own form, which may model the humans' answers. After that, style numbers only.
            round == 0 ? _style : _style.WithoutAnswers(),
            _opt.ChatMaxLength)
        {
            Night = _night?.Snapshot()
        };
    }

    private async Task BotChatLoopAsync(PlayerSeat bot, int round, CancellationToken ct)
    {
        try
        {
            int posted = 0;
            int attempt = 0;
            // Quiet turns do not use up the budget, so cap the attempts as well.
            while (attempt < _opt.BotMessagesPerRound * 3 && posted < _opt.BotMessagesPerRound)
            {
                // Keeping pace with the room: once this bot has said as much as the humans have, it waits for them
                // (unless someone is speaking to it).
                if (posted >= PaceBudget() && !HasWakeMention(bot))
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(Math.Max(250, _opt.BotChatMinDelayMs)), ct);
                    continue;
                }

                attempt++;
                await WaitForTurnAsync(bot, ct);

                // Too close to the end to think of a line and type it. Like a person the timer catches mid-sentence, the
                // bot just shows as typing until the discussion ends, with no message and no call to the agent.
                if (DiscussionLeft() is { } left && left < TimeSpan.FromMilliseconds(_opt.BotLastLineMs))
                {
                    await TypeUntilTheEndAsync(bot, left, ct);
                    break;
                }

                ChatRequest request;
                lock (_gate)
                {
                    // Hand over what was said to the bot since it last spoke, and start collecting afresh.
                    ChatLine[] mentions = [];
                    if (_pendingMentions.TryGetValue(bot.Id, out List<ChatLine>? pending))
                    {
                        mentions = pending.ToArray();
                        pending.Clear();
                    }

                    // Aliases only. A bot is never told who is human and who is a bot.
                    BotContext context = BuildContext(bot, round);
                    request = new ChatRequest(bot.Alias, PersonaText(context.Persona), _room.ContentPolicy, round,
                        RecentLines(), mentions, context.AlivePlayers, context)
                    {
                        RoundNote = RoundNote(bot)
                    };
                }

                string? line;
                string? error;
                bool typingShown = false;
                try
                {
                    DateTimeOffset asked = _clock.UtcNow;
                    line = await _agent.NextChatMessageAsync(request, ct);
                    NoteLatency(bot, _clock.UtcNow - asked);
                    if (line is null) continue;
                    line = PromptText.NormalizeDashes(line);

                    // "Typing" only once there is a line to type: shown while the model thinks, it was followed by nothing
                    // whenever the bot stayed quiet. The thinking time is already taken out of the pause before the turn
                    // (ShortenedBy). Near the end the typing is shortened so the line still lands before the timer.
                    await _broadcaster.Typing(_room, bot.Id, true);
                    typingShown = true;
                    TimeSpan typing = FitTyping(
                        TimeSpan.FromMilliseconds(TypingTargetMs(bot.Id, line.Length, _opt.BotTypingMsPerChar, _opt.BotTypingMaxMs, Random.Shared.NextDouble())),
                        DiscussionLeft(), TimeSpan.FromMilliseconds(_opt.BotEndMarginMs));
                    if (typing > TimeSpan.Zero) await _clock.Delay(typing, ct);

                    error = await PostChatAsync(bot, line, ct);
                }

                finally
                {
                    // Also when the discussion ends mid-typing. The client drops it when the message arrives too.
                    if (typingShown) await _broadcaster.Typing(_room, bot.Id, false);
                }

                if (error is null)
                {
                    posted++;
                    lock (_gate)
                    {
                        if (!_ownLines.TryGetValue(bot.Id, out List<string>? lines)) _ownLines[bot.Id] = lines = [];
                        lines.Add(line.Trim());
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The discussion ended.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot's chat failed", _room.Code);
        }
    }

    /// <summary>
    /// Shows the bot as typing for the rest of the discussion and sends nothing: the end-of-round look of someone still
    /// writing when the timer runs out. The indicator is cleared when the discussion ends.
    /// </summary>
    private async Task TypeUntilTheEndAsync(PlayerSeat bot, TimeSpan left, CancellationToken ct)
    {
        await _broadcaster.Typing(_room, bot.Id, true);
        try
        {
            await _clock.Delay(left, ct);
        }
        catch (OperationCanceledException)
        {
            // The discussion ended, as expected.
        }
        finally
        {
            await _broadcaster.Typing(_room, bot.Id, false);
        }
    }

    /// <summary>How long is left in the discussion, not counting a pause, or null outside a timed discussion.</summary>
    private TimeSpan? DiscussionLeft()
    {
        GameState s = _room.State;
        if (s.Stage != TuringTownStages.Discussion || s.EndsAtUtcMs is not { } end) return null;
        long now = s.PausedAtUtcMs ?? _clock.ToUnixMs(_clock.UtcNow);
        return TimeSpan.FromMilliseconds(Math.Max(0, end - now));
    }

    /// <summary>
    /// The typing time for a ready line, shortened so the line is posted at least <paramref name="margin"/> before the
    /// <paramref name="left"/> time runs out (down to no typing at all). Unchanged when there is no deadline.
    /// </summary>
    internal static TimeSpan FitTyping(TimeSpan typing, TimeSpan? left, TimeSpan margin) =>
        left is { } l ? TimeSpan.FromTicks(Math.Clamp((l - margin).Ticks, 0, Math.Max(0, typing.Ticks))) : typing;

    /// <summary>
    /// How long a bot "types" a line of <paramref name="length"/> characters: <paramref name="msPerChar"/> per character,
    /// scaled by a fixed per-bot speed and a little random variation, and never more than <paramref name="capMs"/>.
    /// </summary>
    internal static int TypingTargetMs(Guid botId, int length, int msPerChar, int capMs, double variation)
    {
        uint seed = BitConverter.ToUInt32(botId.ToByteArray(), 0);
        double speed = 0.85 + seed % 31 / 100.0;
        double jitter = 0.9 + Math.Clamp(variation, 0, 1) * 0.2;
        return (int)Math.Clamp(length * (double)msPerChar * speed * jitter, 0, Math.Max(0, capMs));
    }

    /// <summary>
    /// How many lines this bot may have said by now. Normally the per-round budget; with <see cref="TuringTownOptions.BotPaceToHumans"/>
    /// it follows the humans: about 1.3x what a living human has said this round, and at least one.
    /// </summary>
    private int PaceBudget()
    {
        if (_opt.BotPaceToHumans != true) return _opt.BotMessagesPerRound;

        lock (_gate)
        {
            IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
            HashSet<Guid> humans = seats.Where(s => !s.IsBot).Select(s => s.Id).ToHashSet();
            int living = Math.Max(1, seats.Count(s => !s.IsBot && s.Alive));
            int lines = _chat.Snapshot().Count(m => m.SentAtUtcMs >= _roundStartedMs && humans.Contains(m.PlayerId));
            return Math.Clamp((int)Math.Ceiling(lines / (double)living * 1.3), 1, _opt.BotMessagesPerRound);
        }
    }

    private bool HasWakeMention(PlayerSeat bot)
    {
        lock (_gate)
            return _wake.Contains(bot.Id);
    }

    private void NoteLatency(PlayerSeat bot, TimeSpan took)
    {
        lock (_gate)
        {
            double ms = took.TotalMilliseconds;
            _latencyMs[bot.Id] = _latencyMs.TryGetValue(bot.Id, out double before) ? (before + ms) / 2 : ms;
        }
    }

    /// <summary>
    /// A pause shortened by how long this bot's agent usually takes to answer, so the line lands about when the
    /// pause says it should rather than that much later.
    /// </summary>
    private TimeSpan ShortenedBy(TimeSpan pause, PlayerSeat bot)
    {
        double ms;
        lock (_gate)
            ms = _latencyMs.GetValueOrDefault(bot.Id);

        TimeSpan result = pause - TimeSpan.FromMilliseconds(ms);
        return result < TimeSpan.Zero ? TimeSpan.Zero : result;
    }

    /// <summary>
    /// Waits for the bot's next turn: a random, human-like pause, or a shorter one if somebody @mentions it, so a
    /// bot that is spoken to usually answers soon after instead of ignoring the question.
    /// </summary>
    private async Task WaitForTurnAsync(PlayerSeat bot, CancellationToken ct)
    {
        TaskCompletionSource signal;
        bool alreadyMentioned;
        lock (_gate)
        {
            alreadyMentioned = _wake.Contains(bot.Id);
            signal = _mentionSignals[bot.Id] = GameClock.NewSignal();
        }

        if (!alreadyMentioned)
        {
            using CancellationTokenSource local = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task idle = _clock.Delay(ShortenedBy(GameClock.RandomDelay(_opt.BotChatMinDelayMs, _opt.BotChatMaxDelayMs), bot), local.Token);

            Task first = await Task.WhenAny(idle, signal.Task);
            local.Cancel();
            ct.ThrowIfCancellationRequested();

            try
            {
                await idle;
            }
            catch (OperationCanceledException)
            {
                // We cancelled the idle wait ourselves because the bot was mentioned.
            }

            if (first == idle) return;
        }

        lock (_gate)
            _wake.Remove(bot.Id);

        // Someone spoke to this bot: reply after a short pause, like a person reading and typing.
        await _clock.Delay(ShortenedBy(GameClock.RandomDelay(_opt.BotMentionReplyMinDelayMs, _opt.BotMentionReplyMaxDelayMs), bot), ct);
    }

    private async Task BotVoteAsync(PlayerSeat bot, int round, CancellationToken ct)
    {
        try
        {
            await _clock.Delay(GameClock.RandomDelay(_opt.BotVoteMinDelayMs, _opt.BotVoteMaxDelayMs), ct);

            VoteRequest request;
            lock (_gate)
            {
                // A bot is never told who is human and who is a bot, not even its teammate: it may vote for any
                // living player but itself, and may well pick the other bot without knowing.
                VoteCandidate[] candidates = _room.GetSeats()
                    .Where(s => s.Alive && s.Id != bot.Id)
                    .Select(s => new VoteCandidate(s.Id, s.Alias))
                    .ToArray();
                BotContext context = BuildContext(bot, round);
                request = new VoteRequest(bot.Alias, PersonaText(context.Persona), _room.ContentPolicy, round, candidates, _roundKind == RoundKind.RapidFire ? RapidLines() : RecentLines(), context);
            }

            Guid? choice = await _agent.CastVoteAsync(request, ct);
            if (choice is { } id && request.Candidates.All(c => c.Id != id)) choice = null;
            await _clock.WhenRunning(ct);

            lock (_gate)
            {
                if (_room.State.Stage != TuringTownStages.Voting) return;
                _votes[bot.Id] = choice;
            }

            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The vote ended before this bot cast its own.
        }
        catch (Exception ex)
        {
            // A bot that cannot decide abstains, so the vote is not held up waiting for it.
            _logger.LogWarning(ex, "Room {Room}: a bot's vote failed, it abstains", _room.Code);

            lock (_gate)
            {
                if (_room.State.Stage == TuringTownStages.Voting) _votes[bot.Id] = null;
            }

            await UpdateProgressAsync();
        }
    }
}
