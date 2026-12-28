using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

/// <summary>
/// Runs one Witty Bits game: everyone writes funny answers to prompts, the answers to each prompt go head to head with
/// no authors shown, and everyone else votes. Two paired rounds (the second worth double), then the Last Bit, where
/// everyone answers one prompt. See docs/witty-bits.md.
///
/// Bots play like everyone else and are never labelled: an answer is shown with its author's alias only after the
/// vote, and nothing here says whether that alias is a bot. Lock order is engine gate first, then the room's lock.
/// Broadcasts are never sent while a lock is held.
/// </summary>
public sealed partial class WittyBitsEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasActions, IHasChat, IPreparesContent
{
    private sealed class ContentUnavailableException : Exception { }

    private const string NoAnswer = "No answer";

    // A bot's answer is in this long before the writing stage ends (more than a vote's 2 s: an answer takes the model longer).
    private const int AnswerMarginMs = 3000;

    private readonly Room _room;
    private readonly IWittyBotAgent _agent;
    private readonly IWittyPromptGenerator _prompts;
    private readonly IWittyNarrator _narrator;
    private readonly ISpeechSynthesizer _speech;
    private readonly IContentFilter _contentFilter;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly BotMoods _moods;
    private readonly GameStages _stages;
    private readonly WittyBitsOptions _opt;
    private readonly ILogger _logger;
    private readonly NightContext? _night;
    private readonly IRandomSource _random;
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly EngineKit _kit;
    private CancellationTokenSource _cts => _kit.Lifetime;

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly Dictionary<(string PromptId, Guid PlayerId), string> _answers = [];

    // The bots' answers before BotTyping put a slip in one: a bot must not quote its own answer in the chat, spelled right either.
    private readonly Dictionary<(string PromptId, Guid PlayerId), string> _plainAnswers = [];
    private readonly SeatPoints _points = new();

    // For the Finale: the votes each author won, and the answer with the most votes all game.
    private readonly SeatPoints _votesWon = new();
    private (string Prompt, WittyEntryResult Answer)? _favourite;
    private readonly List<string> _taken = [];
    private IReadOnlyList<WittyAssignment> _writing = [];
    private Dictionary<string, Guid> _entryAuthors = [];
    private HashSet<string> _votable = [];
    private HashSet<Guid> _voters = [];
    private bool _lastBit;
    // The vote has been counted, though the TV may show it a moment longer (while the narrator's line is being read aloud).
    private bool _counted;
    private readonly Dictionary<Guid, string> _votes = [];
    // How each author's answer did in the matchup just scored, for their reaction at its result (cleared each matchup).
    private readonly Dictionary<Guid, (string Text, MoodEvent Outcome)> _ownResults = [];
    private readonly StageSignal _stageDone = new();

    // The prompts being written (a few more than needed, as one or two may be refused), and how many of them came from the
    // generator (set before the task completes).
    private const int SparePrompts = 4;
    private Task<IReadOnlyList<WittyPrompt>>? _generating;
    private int _aiPrompts;

    private readonly TutorialGate _tutorial;
    private readonly ContinueGate _results;

    public WittyBitsEngine(
        Room room,
        IWittyBotAgent agent,
        IWittyPromptGenerator prompts,
        IContentFilter contentFilter,
        IRoomBroadcaster broadcaster,
        TimeProvider time,
        WittyBitsOptions options,
        ILogger logger,
        NightContext? night = null,
        IRandomSource? random = null,
        IWittyNarrator? narrator = null,
        ISpeechSynthesizer? speech = null)
    {
        _random = random ?? CryptoRandomSource.Instance;
        _room = room;
        _kit = new EngineKit(room, broadcaster);
        _agent = agent;
        _prompts = prompts;
        _narrator = narrator ?? new SilentWittyNarrator();
        _speech = speech ?? new NoSpeech();
        _contentFilter = contentFilter;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _moods = new BotMoods(() => _clock.UtcNow);
        _stages = new GameStages(room, broadcaster, _clock, WittyBitsModule.Id, _cts.Token);
        _tutorial = new TutorialGate(room, broadcaster, WittyBitsModule.Id, WittyBitsStages.Tutorial);
        _results = new ContinueGate(room, WittyBitsStages.Results);
        _logger = logger;
        _night = night;
        _chat = new ChatLog(options.TranscriptLimit, options.ChatMinIntervalMs);
    }

    public string GameKey => WittyBitsModule.Id;

    public void Cancel() => _kit.Cancel();

    public void Dispose() => _kit.Dispose();

    /// <summary>The prompts, written while the room is still elsewhere. The seats are the same all night, so their number is known.</summary>
    public void Prepare() => _generating ??= EngineKit.Observed(GeneratePromptsAsync(PromptsNeeded(_room.GetSeats().Count)));

    /// <summary>One prompt per player in each paired round, and the Last Bit's.</summary>
    private int PromptsNeeded(int seats) => _opt.PairRounds * seats + 1;

    // ---------------------------------------------------------------- the game

    public async Task<GameResult> PlayAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            Guid[] order = _room.GetSeats().Select(s => s.Id).ToArray();
            _random.Shuffle(order.AsSpan());
            int n = order.Length;

            // The prompts are written before the game or, at the latest, during the opening. A slow AI does not hold the room
            // up: a round whose prompts are not ready is played on built-in ones, and the AI's come in from the next round.
            int total = PromptsNeeded(n);
            Prepare();
            Task<IReadOnlyList<WittyPrompt>> generating = _generating!;
            await _tutorial.RunAsync(_stages, _clock, TimeSpan.FromSeconds(_opt.TutorialMaxSeconds));
            bool ready = await _clock.ContentReadyAsync(generating, _night);
            ContentLog.Report(_logger, _room.Code, "Witty Bits prompts", _night, ready, ready ? _aiPrompts : 0, total);

            HashSet<string> used = [];
            for (int round = 1; round <= _opt.PairRounds; round++)
            {
                // Round r pairs each player with the one r seats along, so everyone answers two prompts a round.
                int offset = (round - 1) % (n - 1) + 1;
                if (!ready && generating.IsCompletedSuccessfully)
                {
                    ready = true;
                    ContentLog.ReportLate(_logger, _room.Code, "Witty Bits prompts", _night, _aiPrompts);
                }
                IReadOnlyList<WittyPrompt> prompts = await NextPromptsAsync(generating, n, total, used);
                WittyAssignment[] assignments = Enumerable.Range(0, n)
                    .Select(i => new WittyAssignment($"r{round}p{i}", prompts[i].Text, [order[i], order[(i + offset) % n]]))
                    .ToArray();

                await RunWritingAsync(round, lastBit: false, assignments, TimeSpan.FromSeconds(_opt.WritingSeconds));
                for (int i = 0; i < assignments.Length; i++)
                {
                    // The narrator writes one matchup ahead, so a quick vote does not beat it.
                    StartQuips(assignments[i]);
                    if (i + 1 < assignments.Length) StartQuips(assignments[i + 1]);
                    await RunMatchupAsync(round, lastBit: false, i, assignments.Length, assignments[i]);
                }
            }

            int last = _opt.PairRounds + 1;
            WittyAssignment lastBit = new($"r{last}p0", (await NextPromptsAsync(generating, 1, total, used))[0].Text, order);
            await RunWritingAsync(last, lastBit: true, [lastBit], TimeSpan.FromSeconds(_opt.LastBitWritingSeconds));
            StartQuips(lastBit);
            await RunMatchupAsync(last, lastBit: true, 0, 1, lastBit);

            await RunResultsAsync();

            lock (_gate)
                return new GameResult(true, _points.Awards("points"), []) with
                {
                    Highlights = Highlights(),
                    Accolades = _votesWon.Where(v => v.Value > 0)
                        .Select(v => new Accolade("Funniest", v.Key, v.Value, $"{Votes(v.Value)} for their jokes"))
                        .ToArray()
                };
        }
        catch (OperationCanceledException)
        {
            // The room was closed.
        }
        catch (ContentUnavailableException)
        {
            _logger.LogWarning("Room {Room}: could not prepare acceptable Witty Bits prompts", _room.Code);
            await _broadcaster.GameError(_room, "Could not prepare game content for this game.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Witty Bits in room {Room} failed", _room.Code);
        }

        return GameResult.Failed;
    }

    /// <summary>
    /// The next <paramref name="count"/> prompts nobody has seen this game (<paramref name="used"/>): the generated ones
    /// once they are ready, built-in ones until then. <paramref name="total"/> is what the whole game needs.
    /// </summary>
    private async Task<IReadOnlyList<WittyPrompt>> NextPromptsAsync(
        Task<IReadOnlyList<WittyPrompt>> generating, int count, int total, HashSet<string> used)
    {
        IReadOnlyList<WittyPrompt> pool = generating.IsCompleted ? await generating : await BuiltInPromptsAsync(total);
        List<WittyPrompt> next = pool.Where(p => !used.Contains(p.Text)).Take(count).ToList();
        // Too few new ones (a very big room, or a filter that refuses most): repeat rather than stop the game.
        for (int i = 0; next.Count < count; i++) next.Add(pool[i % pool.Count]);
        used.UnionWith(next.Select(p => p.Text));
        return next;
    }

    /// <summary>
    /// The generator's prompts that pass the checks and the content filter, topped up with built-in ones: one bad prompt, or
    /// one too few, does not throw the rest away. If not even a built-in one passes, the game cannot be played.
    /// </summary>
    private async Task<IReadOnlyList<WittyPrompt>> GeneratePromptsAsync(int count)
    {
        ContentPolicy policy = _room.ContentPolicy;
        try
        {
            IReadOnlyList<WittyPrompt> generated = await _prompts.GenerateAsync(new WittyPromptRequest(count + SparePrompts, policy), _cts.Token);
            // The one place generated prompts are checked, whichever generator wrote them. None: the AI gave up.
            if (generated.Count == 0)
                _logger.LogWarning("Room {Room}: no Witty Bits prompts were generated", _room.Code);
            else
            {
                IReadOnlyList<WittyPrompt> usable = WittyPromptValidator.Usable(generated, policy, out IReadOnlyList<string> problems);
                foreach (string problem in problems)
                {
                    AiFallback.Count("witty_prompts_validation");
                    _logger.LogWarning("Room {Room}: a Witty Bits prompt was rejected: {Problem}", _room.Code, problem);
                }
                WittyPrompt[] good = [.. (await _contentFilter.WhereAllowedAsync(usable, p => [p.Text], policy, _cts.Token, gameContent: true)).Take(count)];
                _aiPrompts = good.Length;
                if (good.Length == count) return good;
                if (good.Length > 0)
                {
                    AiFallback.Count("witty_prompts_topup");
                    return [.. good, .. (await BuiltInPromptsAsync(count)).ExceptBy(good.Select(p => p.Text), p => p.Text).Take(count - good.Length)];
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: Witty Bits prompts could not be generated", _room.Code);
        }

        return await BuiltInPromptsAsync(count);
    }

    /// <summary>Built-in prompts that pass the content filter. If not even one does, the game cannot be played.</summary>
    private async Task<IReadOnlyList<WittyPrompt>> BuiltInPromptsAsync(int count)
    {
        ContentPolicy policy = _room.ContentPolicy;
        List<WittyPrompt> fallback = [];
        foreach (WittyPrompt prompt in BuiltInWittyPrompts.Pick(policy, BuiltInWittyPrompts.Count(policy), _random))
        {
            if (await _contentFilter.IsGameContentAllowedAsync(prompt.Text, policy, _cts.Token)) fallback.Add(prompt);
            if (fallback.Count == count) return fallback;
        }

        if (fallback.Count == 0) throw new ContentUnavailableException();
        // A very big room: repeat the allowed prompts rather than stop the game.
        return Enumerable.Range(0, count).Select(i => fallback[i % fallback.Count]).ToArray();
    }

    private async Task RunWritingAsync(int round, bool lastBit, IReadOnlyList<WittyAssignment> assignments, TimeSpan duration)
    {
        lock (_gate)
        {
            _writing = assignments;
            _stageDone.Reset();
        }

        await _stages.EnterAsync(WittyBitsStages.Writing, round, 0, duration, new WritingData(round, lastBit, assignments));
        await UpdateProgressAsync();

        HashSet<Guid> bots = _room.GetSeats().Where(s => s.IsBot).Select(s => s.Id).ToHashSet();
        await _clock.RunStageAsync(duration, _stageDone.Task, ct => assignments
            .SelectMany(a => a.PlayerIds.Where(bots.Contains).Select(bot => BotWriteAsync(bot, a, duration, ct)))
            // The bots chat while they write, like everyone else (about their own prompts, never their answers).
            .Concat(_room.GetSeats().Where(s => s.IsBot)
                .Select(bot => BotChatAsync(bot, WittyChatMoment.Writing,
                    assignments.Where(a => a.PlayerIds.Contains(bot.Id)).Select(a => a.Text).ToArray(), [], false, ct))));

        // A bot whose agent was too slow still answers (with a scripted line), so a missing answer is only ever a human's.
        foreach (WittyAssignment assignment in assignments)
            foreach (Guid bot in assignment.PlayerIds.Where(bots.Contains))
                if (!HasAnswer(assignment.PromptId, bot))
                    await StoreBotAnswerAsync(bot, assignment, BuiltInWittyPrompts.ScriptedAnswer(assignment.Text, Taken(), _random));
    }

    private async Task RunMatchupAsync(int round, bool lastBit, int index, int count, WittyAssignment assignment)
    {
        // Answers in a random order, so the order says nothing about who wrote which.
        Guid[] authors = assignment.PlayerIds.ToArray();
        _random.Shuffle(authors.AsSpan());

        WittyEntry[] entries;
        Dictionary<string, Guid> entryAuthors = [];
        lock (_gate)
        {
            entries = authors.Select((author, i) =>
            {
                string id = ((char)('a' + i)).ToString();
                entryAuthors[id] = author;
                return _answers.TryGetValue((assignment.PromptId, author), out string? text)
                    ? new WittyEntry(id, text, false)
                    : new WittyEntry(id, NoAnswer, true);
            }).ToArray();
        }

        // The Last Bit only shows the answers that were written.
        if (lastBit) entries = entries.Where(e => !e.Missing).ToArray();
        int present = entries.Count(e => !e.Missing);
        if (present == 0) return;

        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        lock (_gate)
        {
            _entryAuthors = entryAuthors;
            _votable = entries.Where(e => !e.Missing).Select(e => e.Id).ToHashSet();
            _voters = (lastBit ? seats : seats.Where(s => !authors.Contains(s.Id))).Select(s => s.Id).ToHashSet();
            _lastBit = lastBit;
            _counted = false;
            _votes.Clear();
            _stageDone.Reset();
        }

        // Two or more answers go to a vote. A lone answer (the other player did not answer) wins by default.
        if (present >= 2)
        {
            TimeSpan duration = TimeSpan.FromSeconds(_opt.MatchupSeconds);
            await _stages.EnterAsync(WittyBitsStages.Matchup, round, index, duration,
                new MatchupData(round, lastBit, index, count, assignment.Text, entries, assignment.PlayerIds));
            await UpdateProgressAsync();

            await _clock.RunStageAsync(duration, _stageDone.Task, ct => seats.Where(s => s.IsBot && IsVoter(s.Id))
                .Select(s => BotVoteAsync(s, assignment.Text, entries, entryAuthors, duration, ct))
                // And react to the answers on the TV. A bot that wrote one of them is told so, only to keep it quiet about it.
                .Concat(seats.Where(s => s.IsBot)
                    .Select(s => BotChatAsync(s, WittyChatMoment.Matchup, [assignment.Text], entries, authors.Contains(s.Id), ct))));
        }

        // Before the score, so that a vote changed meanwhile still counts.
        if (present >= 2) await QuipReadyAsync(assignment.PromptId);
        MatchupResultData result = Score(round, lastBit, index, count, assignment.Text, entries, entryAuthors, seats);

        SpeechClip? spoken = null;
        if (present >= 2 && Quip(assignment.PromptId, result.Answers) is { } quip)
        {
            spoken = await SpokenAsync(quip.Line);
            result = result with { Quip = quip.Line.Text, QuipAnswerId = quip.About.Id, QuipAfterGag = quip.About is { Sweep: true, Votes: > 1 }, QuipSpeech = spoken?.Id };
        }

        TimeSpan show = ResultTime(result, spoken);
        await _stages.EnterAsync(WittyBitsStages.MatchupResult, round, index, show, result);
        // A bot that wrote one of the answers may react to how it did, now that the TV shows who wrote what.
        await _clock.RunStageAsync(show, null, ct => present < 2 ? [] : seats.Where(s => s.IsBot && authors.Contains(s.Id))
            .Select(s => BotChatAsync(s, WittyChatMoment.Result, [assignment.Text], entries, true, ct)));
    }

    private MatchupResultData Score(int round, bool lastBit, int index, int count, string prompt, IReadOnlyList<WittyEntry> entries,
        IReadOnlyDictionary<string, Guid> authors, IReadOnlyList<PlayerSeat> seats)
    {
        lock (_gate)
        {
            _counted = true;
            Dictionary<string, int> votes = entries.ToDictionary(e => e.Id, e => _votes.Values.Count(v => v == e.Id));
            int total = votes.Values.Sum();
            int present = entries.Count(e => !e.Missing);

            WittyEntryResult[] results = entries.Select(e =>
            {
                int v = votes[e.Id];
                bool sweep = false;
                int points;
                if (e.Missing) points = 0;
                else if (lastBit) points = v * _opt.LastBitPointsPerVote;
                else if (present == 1) points = _opt.ForfeitPoints * round;
                else
                {
                    points = total == 0 ? 0 : (int)Math.Round((double)_opt.MatchupPoints * round * v / total, MidpointRounding.AwayFromZero);
                    sweep = total > 0 && v == total;
                    if (sweep) points += _opt.SweepBonus * round;
                }

                Guid author = authors[e.Id];
                string alias = seats.FirstOrDefault(s => s.Id == author).Alias ?? "";
                return new WittyEntryResult(e.Id, e.Text, e.Missing, author, alias, v, points, sweep);
            }).ToArray();

            foreach (WittyEntryResult r in results)
            {
                _points.Add(r.AuthorId, r.Points);
                if (!r.Missing) _taken.Add(r.Text);
                _votesWon.Add(r.AuthorId, r.Votes);
                if (!r.Missing && r.Votes > 0 && (_favourite is null || r.Votes > _favourite.Value.Answer.Votes))
                    _favourite = (prompt, r);
            }

            FeelTheResult(results, present, total);

            // The room just saw who wrote what, so the AI team may remember what the room found funny.
            if (results.Where(r => !r.Missing).OrderByDescending(r => r.Votes).FirstOrDefault() is { Votes: > 0 } best)
                _night?.AddHighlight($"Witty Bits: {best.Alias}'s answer \"{best.Text}\" to \"{prompt}\" won {best.Votes} vote(s).");

            return new MatchupResultData(round, lastBit, index, count, prompt, results);
        }
    }

    /// <summary>
    /// How each author's answer did, as a mood and in words for their reaction: a clean sweep, a win, a loss or not one
    /// vote. Every author alike (a mood is only ever read for a bot); public results only. Call with the gate held.
    /// </summary>
    private void FeelTheResult(IReadOnlyList<WittyEntryResult> results, int present, int total)
    {
        _ownResults.Clear();
        if (present < 2 || total == 0) return;
        int best = results.Max(r => r.Votes);
        foreach (WittyEntryResult r in results.Where(r => !r.Missing))
        {
            MoodEvent outcome = r.Sweep ? MoodEvent.AnswerSwept
                : r.Votes == 0 ? MoodEvent.AnswerShutOut
                : r.Votes == best ? MoodEvent.AnswerWon
                : MoodEvent.AnswerLost;
            string how = outcome switch
            {
                MoodEvent.AnswerSwept => "won every vote",
                MoodEvent.AnswerShutOut => "got no votes at all",
                MoodEvent.AnswerWon => "had the most votes",
                _ => "lost",
            };
            _moods.Feel(r.AuthorId, outcome);
            _ownResults[r.AuthorId] = (PromptJson.Serialize(new { answer = r.Text, votes = r.Votes, of = total, result = how }), outcome);
        }
    }

    /// <summary>The answer the room liked most, for the Finale (under the lock).</summary>
    private Highlight[] Highlights() => _favourite is { } f
        ? [new Highlight("Crowd favourite", $"\u201C{f.Answer.Text}\u201D", $"{f.Prompt} ({Votes(f.Answer.Votes)})", f.Answer.AuthorId)]
        : [];

    private static string Votes(int n) => n == 1 ? "1 vote" : $"{n} votes";

    private async Task RunResultsAsync()
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        Standing[] standings;
        lock (_gate)
            standings = [.. _points.Standings(seats)];

        TimeSpan duration = TimeSpan.FromSeconds(_opt.ResultsSeconds);
        await _stages.EnterAsync(WittyBitsStages.Results, 0, 0, duration, new WittyResultsData(standings));
        await _clock.WaitAsync(duration, _results.Done);
    }

    // ---------------------------------------------------------------- the bots

    private async Task BotWriteAsync(Guid botId, WittyAssignment assignment, TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            if (!_room.TryGetSeat(botId, out PlayerSeat bot)) return;

            // Write within the stage, like a person would, leaving a few seconds to spare.
            TimeSpan pause = GameClock.BotDelay(_opt.BotAnswerMinDelayMs, _opt.BotAnswerMaxDelayMs, stageLength, _random, AnswerMarginMs);
            DateTimeOffset started = _clock.UtcNow;

            string? text = await _agent.WriteAnswerAsync(
                new WittyAnswerRequest(new BotKey(_gameId, botId), bot.Alias, assignment.Text, Taken(), _opt.AnswerMaxLength, _room.ContentPolicy, _night?.Snapshot()), ct);

            TimeSpan left = pause - (_clock.UtcNow - started);
            if (left > TimeSpan.Zero) await _clock.Delay(left, ct);

            await StoreBotAnswerAsync(botId, assignment, text);
        }
        catch (OperationCanceledException)
        {
            // Time is up; a scripted answer fills in.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot could not write its Witty Bits answer", _room.Code);
        }
    }

    /// <summary>
    /// A bot's answer goes through the same checks as a human's. One that fails is replaced by a scripted answer,
    /// which is checked too; if that also fails the bot leaves the prompt unanswered.
    /// </summary>
    private async Task StoreBotAnswerAsync(Guid botId, WittyAssignment assignment, string? text)
    {
        foreach (string? candidate in new[] { text, BuiltInWittyPrompts.ScriptedAnswer(assignment.Text, Taken(), _random) })
        {
            if (candidate is null) continue;
            string typed = Typed(candidate, botId, _opt.BotAnswerTypoPercent, _opt.AnswerMaxLength, keepEnding: true);
            string? clean = await CheckAnswerAsync(typed, CancellationToken.None);
            if (clean is null) continue;

            lock (_gate)
            {
                if (_room.State.Stage != WittyBitsStages.Writing || !_writing.Contains(assignment)) return;
                _answers[(assignment.PromptId, botId)] = clean;
                _plainAnswers[(assignment.PromptId, botId)] = candidate;
            }
            await UpdateProgressAsync();
            return;
        }
    }

    /// <summary>What a bot wrote, now and then with a typing slip in it (see <see cref="BotTyping"/>).</summary>
    private string Typed(string text, Guid botId, int percent, int maxLength, bool keepEnding = false)
    {
        PlayerSeat[] seats = _room.GetSeats().ToArray();
        HashSet<Guid> bots = seats.Where(s => s.IsBot).Select(s => s.Id).ToHashSet();
        StyleProfile style;
        lock (_gate)
            style = StyleProfile.From(_answers.Where(a => !bots.Contains(a.Key.PlayerId)).Select(a => a.Value));
        return BotTyping.Type(text, new BotKey(_gameId, botId), style, percent, maxLength, _random, seats.Select(s => s.Alias).ToArray(), keepEnding);
    }

    private async Task BotVoteAsync(PlayerSeat bot, string prompt, IReadOnlyList<WittyEntry> entries, IReadOnlyDictionary<string, Guid> authors,
        TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            // A bot never votes for its own Last Bit answer, and is never told who wrote the others.
            WittyEntry[] choices = entries.Where(e => !e.Missing && authors[e.Id] != bot.Id).ToArray();
            if (choices.Length == 0) return;

            await _clock.Delay(GameClock.BotDelay(_opt.BotVoteMinDelayMs, _opt.BotVoteMaxDelayMs, stageLength, _random), ct);

            string? choice = await _agent.VoteAsync(new WittyVoteRequest(new BotKey(_gameId, bot.Id), bot.Alias, prompt, choices, _room.ContentPolicy, _night?.Snapshot()), ct);
            // No answer, or one that is not on offer, is an abstention (as in Turing Town).
            if (choice is null || choices.All(c => c.Id != choice)) return;

            lock (_gate)
            {
                if (_room.State.Stage != WittyBitsStages.Matchup || !_voters.Contains(bot.Id)) return;
                _votes[bot.Id] = choice;
            }
            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The vote is over; the bot abstains.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot could not vote in Witty Bits", _room.Code);
        }
    }

    // ---------------------------------------------------------------- helpers

    private bool HasAnswer(string promptId, Guid playerId)
    {
        lock (_gate)
            return _answers.ContainsKey((promptId, playerId));
    }

    private bool IsVoter(Guid playerId)
    {
        lock (_gate)
            return _voters.Contains(playerId);
    }

    private IReadOnlyList<string> Taken()
    {
        lock (_gate)
            return _taken.Concat(_answers.Values).ToArray();
    }

    /// <summary>The cleaned answer if it may be shown, or null.</summary>
    private async Task<string?> CheckAnswerAsync(string? text, CancellationToken ct)
    {
        if (ChatFilter.Check(text, _opt.AnswerMaxLength, out string clean) != ChatCheck.Ok) return null;
        return await _contentFilter.IsAllowedAsync(clean, _room.ContentPolicy, ct) ? clean : null;
    }

    private (string Stage, int Done, int Total) ComputeProgress()
    {
        string stage = _room.State.Stage;
        Dictionary<Guid, PlayerSeat> seats = _room.GetSeats().ToDictionary(s => s.Id);
        bool Required(Guid id) => seats.TryGetValue(id, out PlayerSeat s) && (s.IsBot || s.Connected);

        switch (stage)
        {
            case WittyBitsStages.Writing:
            {
                (string PromptId, Guid Id)[] required = _writing.SelectMany(a => a.PlayerIds.Where(Required).Select(id => (a.PromptId, id))).ToArray();
                return (stage, required.Count(r => _answers.ContainsKey(r)), required.Length);
            }
            case WittyBitsStages.Matchup:
            {
                Guid[] required = _voters.Where(Required).ToArray();
                return (stage, required.Count(_votes.ContainsKey), required.Length);
            }
            default:
                return (stage, 0, 0);
        }
    }

    /// <summary>Tells the room how far along the stage is, and ends it early once everyone required is done.</summary>
    private async Task UpdateProgressAsync()
    {
        (string Stage, int Done, int Total) progress;
        TaskCompletionSource signal;
        long stageSeq;
        lock (_gate)
        {
            stageSeq = _room.StageSeq;
            progress = ComputeProgress();
            signal = _stageDone.Current;
        }

        if (progress.Stage is not (WittyBitsStages.Writing or WittyBitsStages.Matchup)) return;

        await _kit.ReportProgressAsync(stageSeq, progress.Done, progress.Total, signal);
    }

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    public IReadOnlyList<GameActionSpec> Actions => WittyBitsActions.All;

    /// <summary>Applies a checked action (see <see cref="GameActionRouter"/>) with the methods below; bots call those directly.</summary>
    public async Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct)
    {
        Guid seat = command.Actor.Seat ?? Guid.Empty;
        return (command.Action, payload) switch
        {
            (WittyBitsActions.Answer, WittyBitsActions.AnswerPayload p) => await SubmitAnswerAsync(seat, p.PromptId, p.Text),
            (WittyBitsActions.Vote, WittyBitsActions.VotePayload p) => await CastVoteAsync(seat, p.AnswerId),
            (ChatActions.Send, ChatActions.SendPayload p) => await SendChatAsync(seat, p.Text),
            (ChatActions.Typing, ChatActions.TypingPayload p) => await SetTypingAsync(seat, p.Typing),
            _ => GameActionRouter.NotPartOfThisGame
        };
    }

    public bool IsPaused => _clock.IsPaused;

    public Task<string?> SetPausedAsync(bool paused) => _stages.SetPausedAsync(paused);

    public Task<string?> TutorialStepAsync(int step) => _tutorial.StepAsync(step);

    public string? TutorialDone() => _tutorial.Finish();

    public string? EndResults() => _results.Continue();

    /// <summary>The game holds its Results screen until the host or the leader continues.</summary>
    public string? AwaitingContinue => _results.Awaiting;

    string? IAwaitsContinue.Continue() => EndResults();

    public Task NotifyPresenceChangedAsync() => UpdateProgressAsync();

    /// <remarks>Writing: <see cref="Models.YourTurn.Answers"/> follow the player's prompts in the order they were dealt.</remarks>
    public YourTurn? YourTurn(Guid playerId, long stageSeq)
    {
        lock (_gate)
        {
            switch (_room.State.Stage)
            {
                case WittyBitsStages.Writing:
                {
                    string?[] mine = _writing.Where(a => a.PlayerIds.Contains(playerId))
                        .Select(a => _answers.GetValueOrDefault((a.PromptId, playerId))).ToArray();
                    return new YourTurn(stageSeq, mine.Length > 0 && mine.All(a => a is not null), Answers: mine);
                }
                case WittyBitsStages.Matchup:
                    return _votes.TryGetValue(playerId, out string? vote) ? new YourTurn(stageSeq, true, vote) : new YourTurn(stageSeq, false);
                default:
                    return null;
            }
        }
    }

    /// <summary>A player writes (or rewrites) their answer to one of their prompts.</summary>
    public async Task<string?> SubmitAnswerAsync(Guid playerId, string? promptId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_room.State.Stage != WittyBitsStages.Writing) return "Writing time is over.";
        if (_clock.IsPaused) return "The game is paused.";

        WittyAssignment? assignment;
        lock (_gate)
            assignment = _writing.Cast<WittyAssignment?>().FirstOrDefault(a => a!.Value.PromptId == promptId && a.Value.PlayerIds.Contains(playerId));
        if (assignment is null) return "That is not one of your prompts.";

        ChatCheck check = ChatFilter.Check(text, _opt.AnswerMaxLength, out string clean);
        if (check != ChatCheck.Ok) return check == ChatCheck.TooLong ? "That answer is too long." : ChatFilter.Describe(check);
        if (!await _contentFilter.IsAllowedAsync(clean, _room.ContentPolicy, _cts.Token)) return "That answer is not allowed.";

        lock (_gate)
        {
            if (_room.State.Stage != WittyBitsStages.Writing || !_writing.Contains(assignment.Value)) return "Writing time is over.";
            _answers[(assignment.Value.PromptId, playerId)] = clean;
        }

        await UpdateProgressAsync();
        return null;
    }

    /// <summary>A player votes for one answer in the current matchup. They can change it until the vote ends.</summary>
    public async Task<string?> CastVoteAsync(Guid playerId, string? entryId)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_clock.IsPaused) return "The game is paused.";

        lock (_gate)
        {
            if (_room.State.Stage != WittyBitsStages.Matchup || _counted) return "Voting is closed.";
            if (!_voters.Contains(playerId)) return "You wrote one of these, so you sit this vote out.";
            if (entryId is null || !_votable.Contains(entryId)) return "Pick one of the answers.";
            if (_lastBit && _entryAuthors[entryId] == playerId) return "You cannot vote for your own answer.";
            _votes[playerId] = entryId;
        }

        await UpdateProgressAsync();
        return null;
    }
}
