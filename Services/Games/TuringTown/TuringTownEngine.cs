using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

/// <summary>
/// Runs one Turing Town game for a room: Tutorial, Onboarding, then the show (five public questions and a suspicion
/// tap, the hot seat, the big discussion), one deciding vote, then Results. The show beats are in
/// <c>TuringTownEngine.Show.cs</c>. The server is the only source of truth; clients just render the state and send their
/// answers, chat lines and votes.
///
/// Roles live only in the room's seats and never leave the server before the reveal.
/// Lock order is always engine gate first, then the room's lock (the room never calls back into the engine).
/// Broadcasts are never sent while a lock is held.
/// </summary>
public sealed partial class TuringTownEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasChat, IRevealsSeats
{
    internal sealed class ContentUnavailableException : Exception { }

    private readonly Room _room;
    private readonly IBotAgent _agent;
    private readonly OnboardingFormBuilder _form;
    private readonly IShowHost _host;
    private readonly IBotMemoryStore _memory;
    private readonly IGameArchive _archive;
    private readonly IRandomSource _random;
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly IContentFilter _contentFilter;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly ChatLog _chat;
    private readonly TuringTownOptions _opt;
    private readonly ILogger _logger;
    private readonly NightContext? _night;
    private readonly EngineKit _kit;
    private CancellationTokenSource _cts => _kit.Lifetime;

    // Writes stages to the room and pauses or resumes the game, never out of order.
    private readonly GameStages _stages;

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly Dictionary<Guid, OnboardingAnswer[]> _answers = [];
    private readonly Dictionary<Guid, PersonaAnswer[]> _personas = [];
    private readonly Dictionary<Guid, OnboardingAnswer[]> _botAnswers = [];
    private readonly List<RoundOutcome> _history = [];
    private readonly List<ArchivedLine> _archiveChat = [];
    private readonly Dictionary<Guid, List<string>> _ownLines = [];
    private readonly Dictionary<Guid, double> _latencyMs = [];
    private StyleProfile _style = StyleProfile.Empty;
    private long _roundStartedMs;
    private int _humanPoints, _aiPoints;

    // What the night's Saboteur (a human playing for the AI, PlayerSeat.IsSaboteur) earned the AI here by being
    // suspected and voted out. A side award, so no one's standings point at them.
    private int _saboteurPoints;
    private readonly Dictionary<Guid, Guid?> _votes = [];
    private readonly Dictionary<Guid, int> _suspicion = [];
    private RoundKind _roundKind;
    private readonly HashSet<Guid> _unmasked = [];

    // Lines that @mentioned a bot and that it has not answered yet, and a signal that wakes the bot when one arrives.
    private readonly Dictionary<Guid, List<ChatLine>> _pendingMentions = [];
    private readonly Dictionary<Guid, TaskCompletionSource> _mentionSignals = [];

    // Bots that were mentioned and should answer soon (a mention the bot "ignores" stays in _pendingMentions only).
    private readonly HashSet<Guid> _wake = [];
    private IReadOnlyList<OnboardingQuestion> _questions = [];
    private TaskCompletionSource _stageDone = GameClock.NewSignal();

    private readonly TutorialGate _tutorial;
    private readonly ContinueGate _results;
    private Task _archiveTask = Task.CompletedTask;

    // The bots' round notes run in the background (RecordRound). The game stops and waits for them before it clears
    // the bots' memory, so a late note is never written after the clear.
    private readonly List<Task> _roundNotes = [];
    private CancellationTokenSource? _roundNotesStop;

    public TuringTownEngine(
        Room room,
        IBotAgent agent,
        IQuestionGenerator questionGenerator,
        IBotMemoryStore memory,
        IGameArchive archive,
        IContentFilter contentFilter,
        IRoomBroadcaster broadcaster,
        TimeProvider time,
        TuringTownOptions options,
        ILogger logger,
        NightContext? night = null,
        IShowHost? host = null,
        IRandomSource? random = null)
    {
        _random = random ?? CryptoRandomSource.Instance;
        _host = host ?? new ScriptedShowHost();
        _room = room;
        _kit = new EngineKit(room, broadcaster);
        _agent = agent;
        _form = new OnboardingFormBuilder(questionGenerator, contentFilter, options.Mix, _random, logger, room.Code);
        _memory = memory;
        _archive = archive;
        _contentFilter = contentFilter;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, TuringTownModule.Id, _cts.Token);
        _tutorial = new TutorialGate(room, broadcaster, TuringTownModule.Id, TuringTownStages.Tutorial);
        _results = new ContinueGate(room, TuringTownStages.Results);
        _chat = new ChatLog(options.TranscriptLimit, options.ChatMinIntervalMs);
        _logger = logger;
        _night = night;
    }

    /// <summary>
    /// 1 bot for 2-4 humans, 2 bots for 5 or more.
    /// </summary>
    public static int BotCountFor(int humans) => humans <= 4 ? 1 : 2;

    /// <summary>Identifies this game in the bot memory store.</summary>
    internal Guid GameId => _gameId;

    public string GameKey => TuringTownModule.Id;

    /// <summary>What the rounds have earned each side so far (see <see cref="TuringTownOptions.RoundPoints"/>).</summary>
    internal TeamTotals RoundPointTotals => new(_humanPoints, _aiPoints);

    /// <summary>What the Saboteur has earned the AI so far (see <see cref="TuringTownOptions.SaboteurSuspectPoints"/>), for tests.</summary>
    internal int SaboteurPoints
    {
        get
        {
            lock (_gate) return _saboteurPoints;
        }
    }

    /// <summary>
    /// Stops the game early (the host closed the room). <see cref="PlayAsync"/> winds down and returns a failed result.
    /// </summary>
    public void Cancel() => _kit.Cancel();

    public void Dispose() => _kit.Dispose();

    // ---------------------------------------------------------------- the game loop

    public async Task<GameResult> PlayAsync()
    {
        Side? won = null;
        try
        {
            await _broadcaster.RosterChanged(_room);

            // Question generation runs during the tutorial so the AI's latency is hidden.
            Task<IReadOnlyList<OnboardingQuestion>> questions = _form.BuildAsync(_room.ContentPolicy, _cts.Token);

            Task<RunSheet> sheet = PlanShowAsync();

            await RunTutorialAsync();
            _sheet = await sheet;
            await TransitionAsync(ShowBeats.Survey, 0);
            await RunOnboardingAsync(await questions);

            int round = 0;
            Task<string>? topic = null;

            if (_opt.RapidFireSeconds > 0)
            {
                round++;
                await RunRapidFireAsync(round);

                // The host writes the hot topic from these answers while the room is busy judging them.
                if (_opt.HotTopicSeconds > 0)
                {
                    ChatLine[] answers;
                    lock (_gate)
                        answers = RapidLines();
                    topic = LiveTopicAsync(answers);
                }

                await RunVotingAndRevealAsync(round, final: false);
            }

            if (_opt.HotTopicSeconds > 0)
            {
                round++;
                await RunHotTopicAsync(round, topic);
                await RunDiscussionAsync(round, _opt.HotSeatSeconds);
            }

            round++;
            lock (_gate)
                _roundKind = RoundKind.Final;
            // The tap, meter, discussion and final lines play over their own screens, so they need no stage of their own.
            await RunDiscussionAsync(round, _opt.DiscussionSeconds);
            Side winner = await RunVotingAndRevealAsync(round, final: true) ?? Side.Ai;

            await RunResultsAsync(winner);
            won = winner;
        }
        catch (OperationCanceledException)
        {
            // The engine was disposed.
        }
        catch (ContentUnavailableException)
        {
            _logger.LogWarning("Room {Room}: could not prepare acceptable game content", _room.Code);
            await _broadcaster.GameError(_room, "Could not prepare game content for this game.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Game in room {Room} failed", _room.Code);
        }
        finally
        {
            await _archiveTask;
            await StopRoundNotesAsync();
            await ClearMemoryAsync();
        }

        if (won is null) return GameResult.Failed;
        lock (_gate)
        {
            // The winning side's bonus, what each side earned in the votes, and what the Saboteur earned the AI.
            List<Award> awards = [Award.ForTeam(won.Value, _opt.WinPoints ?? TuringTownOptions.DefaultWinPoints, "won Turing Town")];
            if (_humanPoints != 0) awards.Add(Award.ForTeam(Side.Humans, _humanPoints, "the votes"));
            if (_aiPoints != 0) awards.Add(Award.ForTeam(Side.Ai, _aiPoints, "the votes"));
            if (_saboteurPoints != 0) awards.Add(Award.ForTeam(Side.Ai, _saboteurPoints, "the Saboteur"));
            return new GameResult(true, awards, GetUnmasked()) { Highlights = FinaleHighlights(), Accolades = FinaleAccolades() };
        }
    }

    /// <summary>The hot seat's moment, for the Finale (under the lock): the answer shown, and whose it really was.</summary>
    private Highlight[] FinaleHighlights() => _hotSeat is { } id && _shownAnswer is { } shown
        ? [new Highlight("The hot seat", $"“{shown}”",
            $"{(_shownWasTheirs == true ? "Really their answer to" : "Not their answer to")} “{_topic}”", id)]
        : [];

    /// <summary>
    /// The Finale's awards from this game (under the lock): who drew the most votes, and the bot that drew the fewest.
    /// Roles are public by the Finale, which is the only place they are shown.
    /// </summary>
    private Accolade[] FinaleAccolades()
    {
        static string Votes(int n) => n == 1 ? "1 vote" : $"{n} votes";
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        IEnumerable<Accolade> suspected = _suspicion.Where(s => s.Value > 0)
            .Select(s => new Accolade("Most suspected", s.Key, s.Value, $"{Votes(s.Value)} against them"));
        IEnumerable<Accolade> disguised = seats.Where(s => s.IsBot)
            .Select(s => (s.Id, Votes: _suspicion.GetValueOrDefault(s.Id)))
            .Select(b => new Accolade("Master of disguise", b.Id, -b.Votes, $"An AI that drew only {Votes(b.Votes)}"));
        return [.. suspected, .. disguised];
    }

    // A bot's memory only lives for one game.
    private async Task ClearMemoryAsync()
    {
        try
        {
            await _memory.DeleteGameAsync(_gameId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear the bot memory of room {Room}", _room.Code);
        }
    }

    private async Task RunTutorialAsync()
    {
        TimeSpan max = TimeSpan.FromSeconds(_opt.TutorialMaxSeconds);
        await EnterStageAsync(TuringTownStages.Tutorial, 0, 0, max, null);
        await _clock.WaitAsync(max, _tutorial.Done);
    }

    private async Task RunOnboardingAsync(IReadOnlyList<OnboardingQuestion> questions)
    {
        TimeSpan duration = TimeSpan.FromSeconds(_opt.OnboardingSeconds);
        lock (_gate)
        {
            _questions = questions;
            _answers.Clear();
            _stageDone = GameClock.NewSignal();
        }

        await EnterStageAsync(TuringTownStages.Onboarding, 0, 0, duration, new OnboardingData(questions));
        await UpdateProgressAsync();
        await _clock.WaitAsync(duration, CurrentSignal());

        // The bots answer last, so they can match how the humans actually wrote.
        // Answers stay private for the whole game: they only feed the bots' personas and style, and are never
        // sent to any client.
        await BotOnboardingAsync(questions);
    }

    private async Task RunDiscussionAsync(int round, int seconds)
    {
        TimeSpan duration = TimeSpan.FromSeconds(seconds);

        // Mentions from an earlier round are old news.
        lock (_gate)
        {
            _pendingMentions.Clear();
            _mentionSignals.Clear();
            _wake.Clear();
            _roundStartedMs = _clock.ToUnixMs(_clock.UtcNow);
        }

        await EnterStageAsync(TuringTownStages.Discussion, round, 0, duration, CurrentRoundData(_roundKind == RoundKind.Final ? ShowBeats.Discussion : null));

        using CancellationTokenSource stage = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Task[] bots = BotSeats().Select(b => BotChatLoopAsync(b, round, stage.Token)).ToArray();

        await _clock.WaitAsync(duration);

        stage.Cancel();
        await Task.WhenAll(bots);
    }

    private async Task<Side?> RunVotingAndRevealAsync(int round, bool final)
    {
        TimeSpan duration = TimeSpan.FromSeconds(_opt.VotingSeconds);
        lock (_gate)
        {
            _votes.Clear();
            _stageDone = GameClock.NewSignal();
        }

        await EnterStageAsync(TuringTownStages.Voting, round, 0, duration, VotingData());

        using CancellationTokenSource stage = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Task[] bots = BotSeats().Select(b => BotVoteAsync(b, round, stage.Token)).ToArray();

        await UpdateProgressAsync();
        await _clock.WaitAsync(duration, CurrentSignal());

        stage.Cancel();
        await Task.WhenAll(bots);

        // Before the tally, so nobody's screen shows who is out while the announcer is still talking.
        if (final) await TransitionAsync(ShowBeats.Verdict, round);

        (RevealData reveal, bool? suspectIsBot, Guid? suspect) = TallyVotes(final);
        if (!final)
        {
            lock (_gate)
                reveal = reveal with { HostLine = HostLine(ShowBeats.Meter) };
        }
        RecordRound(round, reveal);

        // Each round is worth double the one before, so the final vote matters most. Nobody is told who gained.
        if (suspectIsBot is { } caughtBot)
        {
            int value = _opt.RoundPoints << Math.Min(round - 1, 20);
            if (caughtBot) _humanPoints += value;
            else _aiPoints += value;
        }

        // The Saboteur earns the AI points for topping the first vote, and more for being voted out at the end. Nobody is
        // told until the night's Finale.
        if (suspect is { } top && _room.TryGetSeat(top, out PlayerSeat topSeat) && topSeat.IsSaboteur)
        {
            lock (_gate)
                _saboteurPoints += final ? _opt.SaboteurEliminatedPoints : _opt.SaboteurSuspectPoints;
        }

        // Tell everyone who is out before the reveal, so the voted-out player's own screen switches to watching.
        await _broadcaster.RosterChanged(_room);

        // From here on the bot is public knowledge, announced by the Reveal state itself: the room publishes it with
        // that state, in one step (a join while the reveal waits on a pause must not see it early).
        Guid[] unmask = reveal is { WasBot: true, Eliminated: { } found } ? [found.Id] : [];
        TimeSpan revealTime = TimeSpan.FromSeconds(_opt.RevealSeconds);
        await EnterStageAsync(TuringTownStages.Reveal, round, 0, revealTime, reveal, unmask);
        lock (_gate)
            _unmasked.UnionWith(unmask);
        await _clock.WaitAsync(revealTime);

        // The Final vote is the decision: the humans win only if it caught a bot.
        return final ? reveal.WasBot == true ? Side.Humans : Side.Ai : null;
    }

    // ---------------------------------------------------------------- the meter

    /// <param name="beat">The beat whose line is said over this screen, so its AI host line can show with it.</param>
    private RoundData CurrentRoundData(string? beat = null)
    {
        lock (_gate)
        {
            bool rapid = _roundKind == RoundKind.RapidFire;
            bool hotSeat = _roundKind == RoundKind.HotSeat;
            // Topic answers are never in here: only the one drawn, once the draw is made.
            PlayerInfo? hot = hotSeat && _hotSeat is { } id && _room.TryGetSeat(id, out PlayerSeat seat) ? seat.ToInfo() : null;
            return new RoundData(_roundKind, Meter())
            {
                HotSeat = hot,
                Questions = rapid ? _sheet.Questions : null,
                Topic = hotSeat ? _topic : null,
                ShownAnswer = hot is null ? null : _shownAnswer,
                HostLine = beat is null ? null : HostLine(beat)
            };
        }
    }

    private RoundData VotingData()
    {
        RoundData data = CurrentRoundData(_roundKind switch
        {
            RoundKind.RapidFire => ShowBeats.Tap,
            RoundKind.Final => ShowBeats.Final,
            _ => null
        });
        lock (_gate)
            return _roundKind == RoundKind.RapidFire ? data with { Answers = PublicRapidAnswers() } : data;
    }

    /// <summary>Everyone's share of the suspicion votes so far, most suspected first. Call with the gate held.</summary>
    private SuspicionLevel[] Meter()
    {
        int total = _suspicion.Values.Sum();
        return _room.GetSeats()
            .Select(s =>
            {
                int votes = _suspicion.GetValueOrDefault(s.Id);
                return new SuspicionLevel(s.Id, s.Alias, votes, total == 0 ? 0 : (int)Math.Round(votes * 100.0 / total));
            })
            .OrderByDescending(l => l.Votes)
            .ThenBy(l => l.Alias, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Remembers what the Reveal showed (public information only), then lets each living bot condense its notes in
    /// the background, so the Reveal is never held up.
    /// </summary>
    private void RecordRound(int round, RevealData reveal)
    {
        IReadOnlyList<ChatLine> transcript;
        lock (_gate)
        {
            _history.Add(new RoundOutcome(round, reveal.Eliminated?.Alias, reveal.WasBot, reveal.Tally));
            // The whole room saw the reveal, so the AI team may remember it for the rest of the night.
            _night?.AddHighlight(reveal.Eliminated is { } gone
                ? $"Turing Town final vote: {gone.Alias} was voted out and was {(reveal.WasBot == true ? "an AI" : "a human")}."
                : reveal.Final
                    ? "Turing Town final vote: nobody was voted out."
                    : $"Turing Town round {round}: nobody was voted out, the votes only moved the suspicion meter.");
            long since = _roundStartedMs;
            transcript = _roundKind == RoundKind.RapidFire
                ? RapidLines()
                : _chat.Snapshot().Where(m => m.SentAtUtcMs >= since).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();
        }

        foreach (PlayerSeat bot in BotSeats())
        {
            BotContext context;
            CancellationToken token;
            lock (_gate)
            {
                context = BuildContext(bot, round);
                _roundNotesStop ??= CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                token = _roundNotesStop.Token;
            }

            Task note = Task.Run(async () =>
            {
                try
                {
                    await _agent.EndRoundAsync(new RoundEndRequest(context, _room.ContentPolicy, transcript), token);
                }
                catch (OperationCanceledException)
                {
                    // The game ended.
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Room {Room}: a bot could not write its round notes", _room.Code);
                }
            });
            lock (_gate) _roundNotes.Add(note);
        }
    }

    /// <summary>Stops the round notes still running (the game is over, nobody will read them) and waits for them.</summary>
    private async Task StopRoundNotesAsync()
    {
        Task[] notes;
        CancellationTokenSource? stop;
        lock (_gate)
        {
            notes = _roundNotes.ToArray();
            stop = _roundNotesStop;
            _roundNotesStop = null;
        }

        if (stop is null) return;
        stop.Cancel();
        await Task.WhenAll(notes);
        stop.Dispose();
    }

    /// <summary>
    /// Hands the finished game to the (opt-in) transcript archive. Aliases and game text only: no onboarding answers, no
    /// ids, no tokens. It runs in the background so a slow store never holds up the Results screen.
    /// </summary>
    private void ArchiveInBackground(string winner, IReadOnlyList<RoleReveal> roles)
    {
        GameArchive archive;
        lock (_gate)
        {
            archive = new GameArchive(
                _gameId,
                _clock.UtcNow,
                winner,
                roles.Select(r => new ArchivedPlayer(r.Alias, r.WasBot ? "Bot" : "Human")).ToArray(),
                _questions.Select(q => new ArchivedQuestion(q.Text, q.Kind, q.Options.Select(o => o.Text).ToArray())).ToArray(),
                _history.ToArray(),
                _archiveChat.ToArray());
        }

        _archiveTask = Task.Run(async () =>
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
            try
            {
                await _archive.ArchiveAsync(archive, timeout.Token);
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogWarning(ex, "Room {Room}: archiving the finished game was canceled or timed out", _room.Code);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Room {Room}: could not archive the finished game", _room.Code);
            }
        });
    }

    private async Task RunResultsAsync(Side side)
    {
        // The word the clients and the archive use for the winning side (the wire says "Bots", not "Ai").
        string winner = side == Side.Humans ? "Humans" : "Bots";
        // Every bot is shown; the night's Saboteur stays a human here until the Finale.
        IReadOnlyList<RoleReveal> roles = _room.GetSeats().Select(s => new RoleReveal(s.Id, s.Alias, s.IsBot)).ToArray();
        Guid[] bots = roles.Where(r => r.WasBot).Select(r => r.PlayerId).ToArray();

        ArchiveInBackground(winner, roles);

        TimeSpan duration = TimeSpan.FromSeconds(_opt.ResultsSeconds);
        await EnterStageAsync(TuringTownStages.Results, 0, 0, duration, new ResultsData(winner, roles) { HotSeatWasTheirs = _shownWasTheirs }, bots);
        lock (_gate)
            _unmasked.UnionWith(bots);
        await _clock.WaitAsync(duration, _results.Done);
    }

    // ---------------------------------------------------------------- stage helpers

    private Task EnterStageAsync(string stage, int round, int step, TimeSpan? duration, object? data, IEnumerable<Guid>? unmask = null) =>
        _stages.EnterAsync(stage, round, step, duration, data, unmask);

    private Task CurrentSignal()
    {
        lock (_gate)
            return _stageDone.Task;
    }

    // ---------------------------------------------------------------- progress

    private (string Stage, int Done, int Total) ComputeProgress()
    {
        string stage = _room.State.Stage;
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();

        switch (stage)
        {
            case TuringTownStages.RapidFire:
            {
                PlayerSeat[] required = seats.Where(x => x.Alive && (x.IsBot || x.Connected)).ToArray();
                return (stage, required.Count(x => _rapid.TryGetValue(x.Id, out string?[]? a) && a.All(v => v is not null)), required.Length);
            }
            case TuringTownStages.HotTopic:
            {
                PlayerSeat[] required = seats.Where(x => x.Alive && (x.IsBot || x.Connected)).ToArray();
                return (stage, required.Count(x => _topicAnswers.ContainsKey(x.Id)), required.Length);
            }
            case TuringTownStages.Onboarding:
            {
                // Bots fill in their form after the stage, so they count as done from the start: the total is every
                // seat, like every other stage. A total of only the humans would tell everyone how many bots there are
                // and, with the roster, the early end would too.
                PlayerSeat[] humans = seats.Where(s => !s.IsBot && s.Connected).ToArray();
                int bots = seats.Count(s => s.IsBot);
                return (stage, humans.Count(s => _answers.ContainsKey(s.Id)) + bots, humans.Length + bots);
            }
            case TuringTownStages.Voting:
            {
                // Bots count too, otherwise the vote could end before they have voted.
                PlayerSeat[] required = seats.Where(s => s.Alive && (s.IsBot || s.Connected)).ToArray();
                return (stage, required.Count(s => _votes.ContainsKey(s.Id)), required.Length);
            }
            default:
                return (stage, 0, 0);
        }
    }

    /// <summary>
    /// Tells the room how far along the stage is, and ends the stage early once everyone required is done.
    /// A player who has dropped is not waited for.
    /// </summary>
    private async Task UpdateProgressAsync()
    {
        (string Stage, int Done, int Total) progress;
        TaskCompletionSource signal;
        long stageSeq;
        lock (_gate)
        {
            stageSeq = _room.StageSeq;
            progress = ComputeProgress();
            signal = _stageDone;
        }

        if (progress.Stage is not (TuringTownStages.Onboarding or TuringTownStages.RapidFire or TuringTownStages.HotTopic or TuringTownStages.Voting)) return;

        await _kit.ReportProgressAsync(stageSeq, progress.Done, progress.Total, signal);
    }

    /// <summary>
    /// Call when someone connects or drops, so a vote or form is not held up by a player who left.
    /// </summary>
    public Task NotifyPresenceChangedAsync() => UpdateProgressAsync();

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    public IReadOnlyList<ChatMessage> GetTranscript()
    {
        return _chat.Snapshot();
    }

    /// <summary>
    /// Bots that have already been revealed (voted out and announced, or the game is over). A client that joins
    /// late uses this to show them as robots. Never includes a bot whose reveal has not happened yet.
    /// </summary>
    public IReadOnlyList<Guid> GetUnmasked()
    {
        lock (_gate)
            return _unmasked.ToArray();
    }

    public YourTurn? YourTurn(Guid playerId, long stageSeq)
    {
        lock (_gate)
        {
            return _room.State.Stage switch
            {
                TuringTownStages.Onboarding => new YourTurn(stageSeq, _answers.ContainsKey(playerId)),
                TuringTownStages.RapidFire => _rapid.TryGetValue(playerId, out string?[]? mine)
                    ? new YourTurn(stageSeq, mine.All(a => a is not null), Answers: mine.ToArray())
                    : new YourTurn(stageSeq, false),
                TuringTownStages.HotTopic => _topicAnswers.TryGetValue(playerId, out string? topic)
                    ? new YourTurn(stageSeq, true, Answers: [topic])
                    : new YourTurn(stageSeq, false),
                TuringTownStages.Voting => _votes.TryGetValue(playerId, out Guid? vote)
                    ? new YourTurn(stageSeq, true, vote?.ToString())
                    : new YourTurn(stageSeq, false),
                _ => null
            };
        }
    }

    /// <summary>
    /// The host pauses (or resumes) the game. While paused the stage clock stands still, the bots stay quiet and
    /// players cannot chat or vote. The state carries <see cref="GameState.PausedAtUtcMs"/> so every screen can show it,
    /// and on resume the deadline moves back by however long the pause lasted.
    /// </summary>
    public Task<string?> SetPausedAsync(bool paused) => _stages.SetPausedAsync(paused);

    public bool IsPaused => _clock.IsPaused;

    public Task<string?> TutorialStepAsync(int step) => _tutorial.StepAsync(step);

    public string? TutorialDone() => _tutorial.Finish();

    public string? EndResults() => _results.Continue();

    /// <summary>The game holds its Results screen until the host or the leader continues.</summary>
    public string? AwaitingContinue => _results.Awaiting;

    string? IAwaitsContinue.Continue() => EndResults();

    public async Task<string?> SubmitOnboardingAsync(Guid playerId, IReadOnlyList<OnboardingAnswer?>? answers)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_room.State.Stage != TuringTownStages.Onboarding) return "The form is closed.";

        IReadOnlyList<OnboardingQuestion> questions;
        lock (_gate)
            questions = _questions;

        // Checked against the questions that were asked: unknown or missing questions, wrong option counts and
        // unknown options, free text on a choice question, over-long or leaky text.
        string? error = OnboardingAnswerValidator.Validate(questions, answers, _opt.AnswerMaxLength, out OnboardingAnswer[] cleaned);
        if (error is not null) return error;

        // Only free text can carry anything unwanted; a choice is just option ids from the server's own list.
        foreach (OnboardingAnswer answer in cleaned)
        {
            if (answer.Text is { Length: > 0 } text && !await _contentFilter.IsAllowedAsync(text, _room.ContentPolicy, _cts.Token))
                return "That answer is not allowed.";
        }

        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Onboarding) return "The form is closed.";
            _answers[playerId] = cleaned;
        }

        await UpdateProgressAsync();
        return null;
    }

    public async Task<string?> SendChatAsync(Guid playerId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!seat.Alive) return "You have been voted out. You can only watch now.";
        if (_room.State.Stage != TuringTownStages.Discussion) return "Chat is closed right now.";
        if (_clock.IsPaused) return "The game is paused.";

        if (!_chat.TryTakeTurn(playerId, _clock.UtcNow)) return "Slow down a little.";

        return await PostChatAsync(seat, text, _cts.Token);
    }

    /// <summary>A human started or stopped typing. Ignored unless they could send a message right now.</summary>
    public async Task SetTypingAsync(Guid playerId, bool typing)
    {
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot || !seat.Alive) return;
        if (_room.State.Stage != TuringTownStages.Discussion || (typing && _clock.IsPaused)) return;
        await _broadcaster.Typing(_room, playerId, typing);
    }

    public async Task<string?> CastVoteAsync(Guid playerId, Guid targetId)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!seat.Alive) return "You have been voted out. You can only watch now.";
        if (_clock.IsPaused) return "The game is paused.";

        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Voting) return "Voting is closed.";
            if (targetId == playerId || !_room.TryGetSeat(targetId, out PlayerSeat target) || !target.Alive)
                return "Pick another player who is still in.";
            _votes[playerId] = targetId;
        }

        await UpdateProgressAsync();
        return null;
    }
}
