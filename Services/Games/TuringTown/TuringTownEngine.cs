using System.Security.Cryptography;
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
public sealed partial class TuringTownEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasChat, IRevealsSeats, IHasSecrets
{
    private sealed class ContentUnavailableException : Exception { }

    private readonly Room _room;
    private readonly IBotAgent _agent;
    private readonly IQuestionGenerator _questionGenerator;
    private readonly IShowHost _host;
    private readonly IBotMemoryStore _memory;
    private readonly IGameArchive _archive;
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly IContentFilter _contentFilter;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly ChatLog _chat;
    private readonly TuringTownOptions _opt;
    private readonly ILogger _logger;
    private readonly Action<TuringTownEngine>? _onFinished;
    private readonly NightContext? _night;
    private readonly CancellationTokenSource _cts = new();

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

    // The secret Imposter (a human), chosen when the game starts, and the personal points they earned. Never broadcast
    // before the Results; only the Imposter's own connection is told (SecretFor, IRoomBroadcaster.Secret).
    private Guid? _imposterId;
    private readonly Dictionary<Guid, int> _seatBonus = [];

    internal static readonly SecretInfo ImposterSecret = new("imposter", "You are the Imposter!",
        "Get the room to vote you out as the AI. You score points when they suspect you, and big points if they vote you out " +
        "at the end. Keep it a secret: if you are voted out, the humans lose this game.", TuringTownModule.Id);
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

    private readonly TaskCompletionSource _tutorialDone = GameClock.NewSignal();
    private readonly TaskCompletionSource _resultsDone = GameClock.NewSignal();
    private Task? _loop;
    private Task _archiveTask = Task.CompletedTask;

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
        Action<TuringTownEngine>? onFinished = null,
        NightContext? night = null,
        IShowHost? host = null)
    {
        _host = host ?? new ScriptedShowHost();
        _room = room;
        _agent = agent;
        _questionGenerator = questionGenerator;
        _memory = memory;
        _archive = archive;
        _contentFilter = contentFilter;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, TuringTownModule.Id, _cts.Token);
        _chat = new ChatLog(options.TranscriptLimit, options.ChatMinIntervalMs);
        _logger = logger;
        _onFinished = onFinished;
        _night = night;
    }

    /// <summary>
    /// 1 bot for 2-4 humans, 2 bots for 5 or more.
    /// </summary>
    public static int BotCountFor(int humans) => humans <= 4 ? 1 : 2;

    /// <summary>Identifies this game in the bot memory store.</summary>
    internal Guid GameId => _gameId;

    public string GameKey => TuringTownModule.Id;

    /// <summary>
    /// Completes when a game started with <see cref="Start"/> has ended and the room is back in the lobby.
    /// </summary>
    public Task Completion => _loop ?? Task.CompletedTask;

    /// <summary>What the rounds have earned each side so far (see <see cref="TuringTownOptions.RoundPoints"/>).</summary>
    internal TeamTotals RoundPointTotals => new(_humanPoints, _aiPoints);

    /// <summary>The personal points so far (the Imposter's), for tests.</summary>
    internal IReadOnlyDictionary<Guid, int> SeatBonusTotals
    {
        get
        {
            lock (_gate) return new Dictionary<Guid, int>(_seatBonus);
        }
    }

    /// <summary>
    /// Plays this one game on its own (outside a game night, as the tests do) and puts the room back in the lobby
    /// at the end. The room must already be out of the lobby (see <see cref="Room.TryStart"/>).
    /// </summary>
    public void Start() => _loop = Task.Run(async () =>
    {
        await PlayAsync();
        try
        {
            _room.ResetToLobby();
            await _broadcaster.StateChanged(_room, _room.State);
            await _broadcaster.RosterChanged(_room);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reset room {Room}", _room.Code);
        }

        _onFinished?.Invoke(this);
    });

    /// <summary>
    /// Stops the game early (the host closed the room). The loop winds down and calls <c>onFinished</c>, which disposes the engine.
    /// </summary>
    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    // ---------------------------------------------------------------- the game loop

    public async Task<GameResult> PlayAsync()
    {
        string? won = null;
        try
        {
            await _broadcaster.RosterChanged(_room);

            // Question generation runs during the tutorial so the AI's latency is hidden.
            Task<IReadOnlyList<OnboardingQuestion>> questions = GenerateQuestionsAsync();

            Task<RunSheet> sheet = PlanShowAsync();

            await PickImposterAsync();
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
            string winner = await RunVotingAndRevealAsync(round, final: true) ?? "Bots";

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
            await _broadcaster.GameError(_room, "Could not prepare game content. Please try starting again.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Game in room {Room} failed", _room.Code);
        }
        finally
        {
            await _archiveTask;
            await ClearMemoryAsync();
        }

        if (won is null) return GameResult.Failed;
        lock (_gate)
        {
            // The winning side's bonus, what each side earned in the votes, and the Imposter's personal points.
            List<Award> awards = [Award.ForTeam(won == "Humans" ? Side.Humans : Side.Ai, _opt.WinPoints ?? TuringTownOptions.DefaultWinPoints, "won Turing Town")];
            if (_humanPoints != 0) awards.Add(Award.ForTeam(Side.Humans, _humanPoints, "the votes"));
            if (_aiPoints != 0) awards.Add(Award.ForTeam(Side.Ai, _aiPoints, "the votes"));
            awards.AddRange(_seatBonus.Select(b => Award.ForSeat(b.Key, b.Value, "the Imposter") with { Personal = true }));

            Dictionary<Guid, string> tags = [];
            if (_imposterId is { } imposter) tags[imposter] = SeatTag.Imposter;
            return new GameResult(true, awards, GetUnmasked()) { SeatTags = tags };
        }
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
        await _clock.WaitAsync(max, _tutorialDone.Task);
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

    private async Task<string?> RunVotingAndRevealAsync(int round, bool final)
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

        // The Imposter's personal points: for topping the first vote, and more for being voted out at the end. Nobody is
        // told until the Results.
        lock (_gate)
        {
            if (suspect is { } top && top == _imposterId)
                _seatBonus[top] = _seatBonus.GetValueOrDefault(top) + (final ? _opt.ImposterEliminatedPoints : _opt.ImposterSuspectPoints);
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
        return final ? reveal.WasBot == true ? "Humans" : "Bots" : null;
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
            lock (_gate)
                context = BuildContext(bot, round);

            _ = Task.Run(async () =>
            {
                try
                {
                    await _agent.EndRoundAsync(new RoundEndRequest(context, _room.ContentPolicy, transcript), _cts.Token);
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
        }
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

    /// <summary>
    /// With enough humans, one of them becomes the Imposter. Only their own connection is told; a refreshed phone is told
    /// again by its join result (<see cref="SecretFor"/>).
    /// </summary>
    private async Task PickImposterAsync()
    {
        PlayerSeat[] humans = _room.GetSeats().Where(s => !s.IsBot).ToArray();
        if (!_opt.Imposter || humans.Length < Math.Max(2, _opt.ImposterMinHumans)) return;

        Guid imposter = humans[RandomNumberGenerator.GetInt32(humans.Length)].Id;
        lock (_gate) _imposterId = imposter;
        await _broadcaster.Secret(_room, imposter, ImposterSecret);
    }

    /// <summary>What only this player may know about this game (that they are the Imposter), or null.</summary>
    public SecretInfo? SecretFor(Guid playerId)
    {
        lock (_gate)
            return _imposterId == playerId ? ImposterSecret : null;
    }

    private async Task RunResultsAsync(string winner)
    {
        Guid? imposter;
        lock (_gate) imposter = _imposterId;
        IReadOnlyList<RoleReveal> roles = _room.GetSeats().Select(s => new RoleReveal(s.Id, s.Alias, s.IsBot, s.Id == imposter)).ToArray();
        Guid[] bots = roles.Where(r => r.WasBot).Select(r => r.PlayerId).ToArray();

        ArchiveInBackground(winner, roles);

        TimeSpan duration = TimeSpan.FromSeconds(_opt.ResultsSeconds);
        await EnterStageAsync(TuringTownStages.Results, 0, 0, duration, new ResultsData(winner, roles) { HotSeatWasTheirs = _shownWasTheirs }, bots);
        lock (_gate)
            _unmasked.UnionWith(bots);
        await _clock.WaitAsync(duration, _resultsDone.Task);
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

        await _broadcaster.Progress(_room, new ProgressInfo(stageSeq, progress.Done, progress.Total));
        if (progress.Done >= progress.Total) signal.TrySetResult();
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

    public async Task<string?> TutorialStepAsync(int step)
    {
        if (step is < 0 or > 100) return "That tutorial step does not exist.";

        if (!_room.TryUpdateState(TuringTownStages.Tutorial, s => s with { Step = step }, out GameState state))
            return "The tutorial is not running.";

        await _broadcaster.StateChanged(_room, state);
        return null;
    }

    public string? TutorialDone()
    {
        if (_room.State.Stage != TuringTownStages.Tutorial) return "The tutorial is not running.";
        _tutorialDone.TrySetResult();
        return null;
    }

    public string? EndResults()
    {
        if (_room.State.Stage != TuringTownStages.Results) return "The game is not over yet.";
        _resultsDone.TrySetResult();
        return null;
    }

    /// <summary>The game holds its Results screen until the host or the leader continues.</summary>
    public string? AwaitingContinue => _room.State.Stage == TuringTownStages.Results ? TuringTownStages.Results : null;

    string? IAwaitsContinue.Continue() => EndResults();

    public async Task<string?> SubmitOnboardingAsync(Guid playerId, IReadOnlyList<OnboardingAnswer?>? answers)
    {
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot) return "Unknown player.";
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
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot) return "Unknown player.";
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
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot) return "Unknown player.";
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

    // ---------------------------------------------------------------- chat

    private async Task<string?> PostChatAsync(PlayerSeat sender, string? text, CancellationToken ct)
    {
        // A bot whose answer arrives during a pause holds it until the game resumes.
        if (sender.IsBot) await _clock.WhenRunning(ct);
        if (sender.IsBot && text is not null) text = PromptText.NormalizeDashes(text);
        ChatCheck check = ChatFilter.Check(text, _opt.ChatMaxLength, out string cleaned);
        if (check != ChatCheck.Ok) return ChatFilter.Describe(check);
        if (!await _contentFilter.IsAllowedAsync(cleaned, _room.ContentPolicy, ct)) return "That message is not allowed.";

        IReadOnlyList<PlayerSeat> mentioned =
            MentionParser.Find(cleaned, _room.GetSeats().Where(s => s.Id != sender.Id), _opt.MaxMentionsPerMessage);

        ChatMessage message;
        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Discussion) return "Chat is closed right now.";

            message = new ChatMessage(Guid.NewGuid(), sender.Id, sender.Alias, sender.Color, sender.CharacterId, cleaned,
                _clock.ToUnixMs(_clock.UtcNow), mentioned.Select(s => s.Id).ToArray());
            _chat.Add(message);
            if (_archive is not NullGameArchive)
                _archiveChat.Add(new ArchivedLine(sender.Alias, cleaned,
                    DateTimeOffset.FromUnixTimeMilliseconds(message.SentAtUtcMs), sender.IsBot, _room.State.Round));

            // A bot that was spoken to will answer, rather than waiting for its usual turn.
            foreach (PlayerSeat seat in mentioned.Where(s => s.IsBot))
            {
                if (!_pendingMentions.TryGetValue(seat.Id, out List<ChatLine>? pending))
                    _pendingMentions[seat.Id] = pending = [];
                pending.Add(new ChatLine(sender.Alias, cleaned));

                // Not every question gets an instant answer: now and then the bot only gets to it on its next normal
                // turn (the line stays pending and is handed over then).
                if (RandomNumberGenerator.GetInt32(100) < _opt.BotMentionIgnorePercent) continue;

                _wake.Add(seat.Id);
                if (_mentionSignals.TryGetValue(seat.Id, out TaskCompletionSource? signal)) signal.TrySetResult();
            }
        }

        await _broadcaster.ChatMessage(_room, message);
        return null;
    }

    private IReadOnlyList<ChatLine> RecentLines() =>
        _chat.Recent(_opt.BotContextLines).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();

    // ---------------------------------------------------------------- the bots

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

    // ---------------------------------------------------------------- voting

    /// <summary>
    /// Adds this round's votes to the meter. Only the final round eliminates: the player with the most votes, with a tie
    /// settled by who was more suspected in the earlier rounds. Still tied, or no votes, eliminates nobody.
    /// Also says whether the round's top suspect is a bot (null when there is none), for the points only.
    /// </summary>
    private (RevealData Reveal, bool? SuspectIsBot, Guid? Suspect) TallyVotes(bool final)
    {
        lock (_gate)
        {
            Dictionary<Guid, PlayerSeat> seats = _room.GetSeats().ToDictionary(s => s.Id);
            VoteTally.Result result = VoteTally.Plurality(_votes.Values, id => seats.TryGetValue(id, out PlayerSeat seat) && seat.Alive);

            VoteCount[] tally = result.Counts
                .Select(kv => new VoteCount(seats[kv.Key].Alias, kv.Value))
                .OrderByDescending(v => v.Votes)
                .ThenBy(v => v.Alias, StringComparer.Ordinal)
                .ToArray();

            Guid? suspect = result.Winner;
            if (final && suspect is null && result.Counts.Count > 0)
            {
                int top = result.Counts.Max(kv => kv.Value);
                Guid[] tied = result.Counts.Where(kv => kv.Value == top).Select(kv => kv.Key).ToArray();
                int most = tied.Max(id => _suspicion.GetValueOrDefault(id));
                Guid[] mostSuspected = tied.Where(id => _suspicion.GetValueOrDefault(id) == most).ToArray();
                if (mostSuspected.Length == 1) suspect = mostSuspected[0];
            }

            foreach (KeyValuePair<Guid, int> count in result.Counts)
                _suspicion[count.Key] = _suspicion.GetValueOrDefault(count.Key) + count.Value;

            bool? suspectIsBot = suspect is { } top1 ? seats[top1].IsBot : null;
            if (final && suspect is { } caught)
            {
                PlayerSeat eliminated = seats[caught];
                _room.Eliminate(eliminated.Id);
                return (new RevealData(eliminated.ToInfo() with { Alive = false }, eliminated.IsBot, tally, true, Meter()), suspectIsBot, suspect);
            }

            return (new RevealData(null, null, tally, final, Meter()), suspectIsBot, suspect);
        }
    }
}
