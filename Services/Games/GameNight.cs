using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>A game the night can play: how the planner sees it, and how to make its engine.</summary>
public sealed record NightGameEntry(PlannableGame Info, Func<IGameEngine> Create);

/// <summary>
/// The games the host picked, in order (see <see cref="RoomSettings.Games"/>). The night then skips Planning. After a
/// single game, the Finale is played only when <paramref name="FinalReveal"/> is on.
/// </summary>
public sealed record NightLineup(IReadOnlyList<NightGameEntry> Order, bool FinalReveal);

/// <summary>
/// Runs one game night for a room: the AI team plans the order (Planning), each game is played in turn with a
/// Scoreboard between them, and the Finale shows whether the humans or the AI scored more. Then the room goes back to
/// the lobby and the bots leave. The same seats play every game. See docs/game-night.md.
///
/// Like an engine, the night is the only source of truth for its own stages and never sends a role before it is
/// public: team totals stay hidden until every bot has been unmasked (a total could point at one bot's points).
///
/// The night may also have a Saboteur (<see cref="RoomSettings.Saboteur"/>): one human, picked here at random, who
/// plays for the AI side until the Finale. Only that player is told (<see cref="SecretFor"/>); while the setting is
/// on, team totals stay hidden until the Finale, whether or not anyone was picked.
/// </summary>
public sealed partial class GameNight : IDisposable
{
    /// <summary>How many of a game's highlights the Finale shows.</summary>
    public const int MaxHighlightsPerGame = 2;

    // A planner line that talks about a Saboteur could say whether there is one tonight.
    [GeneratedRegex(@"(?i)\b(?:sabot\w*|traitors?|moles?|spy|spies|turncoats?|double agents?|insiders?|one of (?:you|your own))\b")]
    private static partial Regex SaboteurTalk { get; }

    private readonly Room _room;
    private readonly IReadOnlyList<NightGameEntry> _catalog;
    private readonly IGameNightPlanner _planner;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly GameStages _stages;
    private readonly GameNightOptions _opt;
    private readonly ILogger _logger;
    private readonly Action<GameNight>? _onFinished;
    private readonly NightContext _context;
    private readonly NightLineup? _lineup;
    private readonly IRandomSource _random;
    private readonly SaboteurMode _saboteurMode;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>What the Saboteur's phone is told, for the whole night (a client shows it in every game).</summary>
    internal static readonly SecretInfo SaboteurSecret = new("saboteur", "You are the Saboteur!",
        "You are secretly playing for the AI tonight. Every point you score counts for the AI team, and you win if the AI " +
        "wins. You do not know who the AI players are, and they do not know you. In Turing Town, write like an AI and get " +
        "the room to pick your card. Keep it secret until the end of the night.", GameIds.Night);

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private IGameEngine? _current;
    // The next game's engine, made early so its content is written while something else is on the TV.
    private (NightGameEntry Entry, IGameEngine Engine)? _next;
    private readonly HashSet<Guid> _unmasked = [];

    // What the games offered for the Finale: their highlights (with the game they came from) and award candidates.
    private readonly List<(NightGame Game, Highlight Highlight)> _highlights = [];
    private readonly List<Accolade> _accolades = [];
    private readonly SeatPoints _seatPoints = new();
    private int _humans;
    private int _ai;
    private readonly StageSignal _continue = new();
    // The stage occurrence (GameState.StageSeq) a Continue has already moved on from: a second press for it is a no-op.
    private long _continuedSeq;
    private Task? _loop;

    public GameNight(
        Room room,
        IReadOnlyList<NightGameEntry> catalog,
        IGameNightPlanner planner,
        IRoomBroadcaster broadcaster,
        TimeProvider time,
        GameNightOptions options,
        ILogger logger,
        Action<GameNight>? onFinished = null,
        NightContext? context = null,
        NightLineup? lineup = null,
        IRandomSource? random = null)
    {
        _room = room;
        _catalog = catalog;
        _planner = planner;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, GameIds.Night, _cts.Token);
        _logger = logger;
        _onFinished = onFinished;
        _context = context ?? new NightContext();
        _lineup = lineup is { Order.Count: > 0 } ? lineup : null;
        _random = random ?? CryptoRandomSource.Instance;
        // The settings are locked once the room has left the lobby, so this is tonight's for good.
        _saboteurMode = room.GetSnapshot().Settings.Saboteur;
    }

    /// <summary>What the AI team knows about the night so far (shared by every bot).</summary>
    public NightContext Context => _context;

    /// <summary>Completes when the night has ended and the room is back in the lobby.</summary>
    public Task Completion => _loop ?? Task.CompletedTask;

    /// <summary>The engine of the game being played, or null during the night's own stages.</summary>
    public IGameEngine? Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    /// <summary>The team totals so far (for tests and logs; never sent while a bot is hidden).</summary>
    public TeamTotals Totals
    {
        get
        {
            lock (_gate)
                return new TeamTotals(_humans, _ai);
        }
    }

    /// <summary>
    /// What only this player may know about the night (that they are the Saboteur), or null. A refreshed phone is told
    /// again through its join result.
    /// </summary>
    public SecretInfo? SecretFor(Guid playerId) =>
        _room.TryGetSeat(playerId, out PlayerSeat seat) && seat.IsSaboteur ? SaboteurSecret : null;

    /// <summary>Starts the night. The room must already be out of the lobby (see <see cref="Room.TryStart"/>).</summary>
    public void Start() => _loop = Task.Run(RunAsync);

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

        Current?.Cancel();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    // ---------------------------------------------------------------- the night

    private async Task RunAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            IReadOnlyList<NightGameEntry> order;
            if (_lineup is { } picked)
            {
                order = UseLineup(picked);
                // The host picked the games, so the AI team is never asked: "AI decides" falls back to the dice.
                await PickSaboteurAsync(aiSays: null);
            }
            else order = await PlanAsync();

            List<NightGame> played = [];

            for (int i = 0; i < order.Count; i++)
            {
                NightGameEntry entry = order[i];
                // A game that failed is left out of the night (no points), and the night goes on.
                if (await PlayAsync(entry, next: i + 1 < order.Count ? order[i + 1] : null)) played.Add(ToNightGame(entry));

                if (i < order.Count - 1)
                    await ScoreboardAsync(played, ToNightGame(order[i + 1]));
            }

            // A single game the host picked ends without the Finale when the host turned the final reveal off.
            if (_lineup is not { Order.Count: 1, FinalReveal: false }) await FinaleAsync();
        }
        catch (OperationCanceledException)
        {
            // The room was closed.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Game night in room {Room} failed", _room.Code);
        }
        finally
        {
            DropPrepared();
            await EndAsync();
        }
    }

    private static NightGame ToNightGame(NightGameEntry entry) => new(entry.Info.GameId, entry.Info.Title);

    /// <summary>The AI team chooses the order. A missing, slow or invalid plan is replaced by a random order.</summary>
    private async Task<IReadOnlyList<NightGameEntry>> PlanAsync()
    {
        TimeSpan max = TimeSpan.FromSeconds(_opt.PlanningMaxSeconds);
        await EnterStageAsync(NightStages.Planning, TimeSpan.FromSeconds(_opt.PlanningMaxSeconds + _opt.PlanRevealSeconds), new PlanningData([], null));

        IReadOnlyList<PlannableGame> games = _catalog.Select(c => c.Info).ToArray();
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        // The AI team is asked about a Saboteur only when the host let it decide (and tonight could have one).
        GameNightPlanRequest request = new(games, seats.Select(s => s.Alias).ToArray(), seats.Count(s => s.IsBot), _room.ContentPolicy,
            SaboteurAllowed: _saboteurMode == SaboteurMode.AiDecides && SaboteurAllowed());

        GameNightPlan? plan = null;
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(max);
            plan = await _planner.PlanAsync(request, timeout.Token).WaitAsync(max, _cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: the AI could not plan the night", _room.Code);
        }

        if (plan is null || !plan.IsValidFor(games))
        {
            if (plan is not null) _logger.LogWarning("Room {Room}: the AI's plan was not a valid order, using a random one", _room.Code);
            plan = ScriptedGameNightPlanner.RandomPlan(games);
        }

        NightGameEntry[] order = plan.Order.Select(id => _catalog.First(c => c.Info.GameId == id)).ToArray();
        Prepare(order[0]);
        string? line = PlanLine(plan.Line);
        // Every screen must look the same whether or not there is a Saboteur, so the AI's line may not talk about one.
        if (line is not null && _saboteurMode != SaboteurMode.Off && SaboteurTalk.IsMatch(line)) line = null;
        _context.SetPlan(order.Select(e => e.Info.Title).ToArray());
        _context.SetScore(Standings(), null);
        // A random replacement plan has no answer (null): the dice decide.
        await PickSaboteurAsync(aiSays: request.SaboteurAllowed ? plan.Saboteur : null);

        TimeSpan reveal = TimeSpan.FromSeconds(_opt.PlanRevealSeconds);
        await EnterStageAsync(NightStages.Planning, reveal, new PlanningData(order.Select(ToNightGame).ToArray(), line));
        await _clock.WaitAsync(reveal);
        return order;
    }

    /// <summary>The host picked the games: no Planning stage, but the AI team still learns the order.</summary>
    private IReadOnlyList<NightGameEntry> UseLineup(NightLineup lineup)
    {
        _context.SetPlan(lineup.Order.Select(e => e.Info.Title).ToArray());
        _context.SetScore(Standings(), null);
        Prepare(lineup.Order[0]);
        return lineup.Order;
    }

    /// <summary>
    /// Makes a game's engine before its turn and lets it start writing its content (<see cref="IPreparesContent"/>).
    /// Anything that goes wrong here only means the engine is made when the game starts.
    /// </summary>
    private void Prepare(NightGameEntry entry)
    {
        IGameEngine? engine = null;
        try
        {
            engine = entry.Create();
            (engine as IPreparesContent)?.Prepare();
            lock (_gate) _next = (entry, engine);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: {Game} could not be prepared early", _room.Code, entry.Info.GameId);
            engine?.Cancel();
            engine?.Dispose();
        }
    }

    /// <summary>The engine made early for <paramref name="entry"/>, or a new one.</summary>
    private IGameEngine TakeEngine(NightGameEntry entry)
    {
        lock (_gate)
        {
            if (_next is { } next && ReferenceEquals(next.Entry, entry))
            {
                _next = null;
                return next.Engine;
            }
        }
        return entry.Create();
    }

    /// <summary>The night ended before the prepared game started: stop what it is writing.</summary>
    private void DropPrepared()
    {
        IGameEngine? unused;
        lock (_gate)
        {
            unused = _next?.Engine;
            _next = null;
        }
        unused?.Cancel();
        unused?.Dispose();
    }

    /// <summary>Whether tonight's setting may make anyone the Saboteur (see <see cref="RoomSettings.Saboteur"/>).</summary>
    private bool SaboteurAllowed() =>
        _saboteurMode != SaboteurMode.Off
        // Without the Finale nobody would ever learn who it was.
        && _lineup is not { Order.Count: 1, FinalReveal: false }
        && _room.GetSeats().Count(s => !s.IsBot) >= Math.Max(2, _opt.SaboteurMinHumans);

    /// <summary>
    /// Decides whether tonight has a Saboteur and, if so, makes one human it at random and tells only them.
    /// <paramref name="aiSays"/> is the AI team's answer when the setting lets it decide; without one, the dice decide
    /// (<see cref="GameNightOptions.SaboteurChance"/>). The AI never picks the person.
    /// </summary>
    private async Task PickSaboteurAsync(bool? aiSays)
    {
        if (!SaboteurAllowed()) return;
        bool tonight = _saboteurMode == SaboteurMode.On || (aiSays ?? _random.NextDouble() < _opt.SaboteurChance);
        if (!tonight) return;

        PlayerSeat[] humans = _room.GetSeats().Where(s => !s.IsBot).ToArray();
        Guid saboteur = _random.Pick(humans).Id;
        if (!_room.AssignSaboteur(saboteur)) return;
        await _broadcaster.Secret(_room, saboteur, SaboteurSecret);
    }

    /// <summary>The planner's line is shown on every screen, so it is kept short and single-line.</summary>
    private static string? PlanLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        string clean = PromptText.Sanitize(line.ReplaceLineEndings(" "), 140).Trim();
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>Plays one game while <paramref name="next"/> is prepared. Returns false if it failed (the night skips it). A closed room throws OperationCanceledException.</summary>
    private async Task<bool> PlayAsync(NightGameEntry entry, NightGameEntry? next)
    {
        // Paused in the last moment of the night's own screen: the game waits, since its clock is its own.
        await _clock.WhenRunning(_cts.Token);
        _room.ReviveAll();
        _context.StartGame(entry.Info.Title);

        IGameEngine engine = TakeEngine(entry);
        lock (_gate)
            _current = engine;
        // From here a pause goes to the game. One that slipped in just before would hold the night's clock for good.
        _clock.Resume();
        // Cancel() sets the night's token before it reads Current: a cancel that landed between games, before this engine
        // was current, is seen here, so the next game never plays on in a closed room.
        if (_cts.IsCancellationRequested) engine.Cancel();
        // The next game's content is written while this one is played.
        else if (next is not null) Prepare(next);

        GameResult outcome;
        try
        {
            outcome = await engine.PlayAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogError(ex, "Room {Room}: {Game} threw", _room.Code, entry.Info.GameId);
            outcome = GameResult.Failed;
        }
        finally
        {
            lock (_gate)
            {
                _current = null;
                if (engine is IRevealsSeats reveals)
                    foreach (Guid id in reveals.GetUnmasked())
                        _unmasked.Add(id);
            }

            engine.Dispose();
        }

        _cts.Token.ThrowIfCancellationRequested();
        if (!outcome.Completed)
        {
            // Only the night cancels a game, so this one failed. The night goes on without it and keeps its scores.
            _logger.LogWarning("Room {Room}: {Game} failed and is skipped", _room.Code, entry.Info.GameId);
            await _broadcaster.GameError(_room, $"{entry.Info.Title} ran into a problem, so the night moves on without it.");
            return false;
        }

        lock (_gate)
        {
            NightGame game = new(entry.Info.GameId, entry.Info.Title);
            _highlights.AddRange(outcome.Highlights.Take(MaxHighlightsPerGame).Select(h => (game, h)));
            _accolades.AddRange(outcome.Accolades);
        }
        AddScore(outcome);
        return true;
    }

    private void AddScore(GameResult outcome)
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        TeamTotals points = Score(outcome, seats);
        lock (_gate)
        {
            _humans += points.Humans;
            _ai += points.Ai;
            foreach ((Guid id, int p) in outcome.SeatPoints())
                _seatPoints.Add(id, p);
            foreach (Guid id in outcome.Unmasked)
                _unmasked.Add(id);
        }

        // The bots see the score the room sees: standings always, team totals only once they are public.
        _context.SetScore(Standings(), PublicTotals());
    }

    /// <summary>
    /// What one game adds to each team. A side award goes to that side. Seat awards give each team the <b>average</b>
    /// points of its seats, so a big human table does not beat one bot just by having more players; the Saboteur's
    /// seat counts for the AI (<see cref="PlayerSeat.OnAiSide"/>).
    /// </summary>
    internal static TeamTotals Score(GameResult outcome, IReadOnlyList<PlayerSeat> seats)
    {
        IReadOnlyDictionary<Guid, int> seatPoints = outcome.SeatPoints();
        int humans = Average(seats.Where(s => !s.OnAiSide)), ai = Average(seats.Where(s => s.OnAiSide));

        foreach (Award award in outcome.Awards)
        {
            if (award.Recipient is not AwardRecipient.Team team) continue;
            if (team.Side == Side.Humans) humans += award.Points;
            else ai += award.Points;
        }

        return new TeamTotals(humans, ai);

        int Average(IEnumerable<PlayerSeat> team)
        {
            int[] points = team.Select(s => seatPoints.GetValueOrDefault(s.Id)).ToArray();
            return points.Length == 0 ? 0 : (int)Math.Round(points.Average(), MidpointRounding.AwayFromZero);
        }
    }

    private IReadOnlyList<Standing> Standings()
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        lock (_gate)
            return _seatPoints.Standings(seats);
    }

    /// <summary>
    /// The team totals, or null while any bot is still hidden. While the night may have a Saboteur they stay hidden
    /// until the Finale, picked or not: the humans' average could point at the one human it leaves out, and totals
    /// shown only on nights without one would say there is none.
    /// </summary>
    private TeamTotals? PublicTotals()
    {
        if (_saboteurMode != SaboteurMode.Off) return null;
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        lock (_gate)
            return seats.Where(s => s.IsBot).All(s => _unmasked.Contains(s.Id)) ? new TeamTotals(_humans, _ai) : null;
    }

    private async Task ScoreboardAsync(IReadOnlyList<NightGame> played, NightGame next)
    {
        await _broadcaster.RosterChanged(_room);
        TimeSpan duration = TimeSpan.FromSeconds(_opt.ScoreboardSeconds);
        Task signal = NewContinueSignal();
        await EnterStageAsync(NightStages.Scoreboard, duration, new ScoreboardData(played.ToArray(), next, Standings(), PublicTotals()));
        await _clock.WaitAsync(duration, signal);
    }

    private async Task FinaleAsync()
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        RoleReveal[] roles = seats.Select(s => new RoleReveal(s.Id, s.Alias, s.IsBot, s.IsSaboteur)).ToArray();
        TeamTotals totals;
        lock (_gate)
            totals = new TeamTotals(_humans, _ai);
        Guid[] bots = roles.Where(r => r.WasBot).Select(r => r.PlayerId).ToArray();

        string winner = totals.Humans > totals.Ai ? "Humans" : totals.Ai > totals.Humans ? "AI" : "Tie";
        IReadOnlyList<Standing> standings = Standings();
        await HighlightsAsync(seats, standings);

        TimeSpan duration = TimeSpan.FromSeconds(_opt.FinaleSeconds);
        Task signal = NewContinueSignal();
        string goodbye = NarrationManifest.PickGoodbye(_room.LastGoodbye);
        _room.LastGoodbye = goodbye;
        // Every bot becomes public with the Finale state itself (see Room.SetState).
        await EnterStageAsync(NightStages.Finale, duration, new FinaleData(winner, totals, standings, roles) { Goodbye = goodbye, Names = _room.RealNames() }, bots);
        lock (_gate)
            _unmasked.UnionWith(bots);
        await _clock.WaitAsync(duration, signal);
    }

    /// <summary>
    /// Before the winner: each game's best moments and a few awards, when the games gave any. Nothing is unmasked here,
    /// so who won and who was an AI still come out together, with the Finale.
    /// </summary>
    private async Task HighlightsAsync(IReadOnlyList<PlayerSeat> seats, IReadOnlyList<Standing> standings)
    {
        Dictionary<Guid, string> aliases = seats.ToDictionary(s => s.Id, s => s.Alias);
        HighlightsData data;
        lock (_gate)
            data = new HighlightsData(
                _highlights.Select(x => new FinaleHighlight(x.Game.GameId, x.Game.Title, x.Highlight.Title, x.Highlight.Text,
                    x.Highlight.Detail, x.Highlight.PlayerId, x.Highlight.PlayerId is { } id ? aliases.GetValueOrDefault(id) : null)).ToArray(),
                Superlatives.Pick(_accolades, standings));
        if (data.Highlights.Count == 0 && data.Superlatives.Count == 0) return;

        TimeSpan duration = TimeSpan.FromSeconds(_opt.HighlightsSeconds);
        Task signal = NewContinueSignal();
        await EnterStageAsync(NightStages.Highlights, duration, data);
        await _clock.WaitAsync(duration, signal);
    }

    private async Task EndAsync()
    {
        try
        {
            _room.ResetToLobby();
            await _broadcaster.StateChanged(_room, _room.State);
            // The roster, and with it the room's snapshot (phase and player count, now without the bots).
            await _broadcaster.RosterChanged(_room);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reset room {Room}", _room.Code);
        }

        _onFinished?.Invoke(this);
    }

    private async Task EnterStageAsync(string stage, TimeSpan duration, object data, IEnumerable<Guid>? unmask = null)
    {
        _cts.Token.ThrowIfCancellationRequested();
        await _stages.EnterAsync(stage, 0, 0, duration, data, unmask);
    }

    private Task NewContinueSignal()
    {
        lock (_gate)
        {
            _continue.Reset();
            return _continue.Task;
        }
    }

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    /// <summary>
    /// The host pauses or resumes whatever is on: the game being played, or the night's own screen. In the moment between
    /// the two it is refused, so a pause can never land on one clock and be lifted from the other.
    /// </summary>
    public async Task<string?> SetPausedAsync(bool paused)
    {
        try
        {
            return Current switch
            {
                null => await _stages.SetPausedAsync(paused),
                IHasPause game => await game.SetPausedAsync(paused),
                _ => "This game cannot be paused."
            };
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return "The game is over.";
        }
    }

    public bool IsPaused => Current is { } game ? game is IHasPause { IsPaused: true } : _clock.IsPaused;

    /// <summary>
    /// The host or leader moves on: past a game's Results, past the Scoreboard to the next game, or from the Finale
    /// back to the lobby. <paramref name="stageSeq"/> names the screen they pressed it on
    /// (<see cref="GameState.StageSeq"/>): a press for a screen that is already over is refused, and a second press for
    /// the same screen (the host and the leader together, or a double tap) does nothing, so the night never skips a stage.
    /// </summary>
    public string? Continue(long stageSeq)
    {
        // Checked and used up under one lock: two presses at once cannot both move the night on. The next stage's
        // signal is also made under this lock (NewContinueSignal), so this can only ever complete the current one.
        lock (_gate)
        {
            GameState state = _room.State;
            if (state.StageSeq != stageSeq) return "That part is already over.";
            if (_continuedSeq == stageSeq) return null;
            if (state.PausedAtUtcMs is not null) return "The game is paused.";

            // A game that holds a screen (its Results) until someone continues.
            if (_current is IAwaitsContinue awaiting && awaiting.AwaitingContinue is { } held && held == state.Stage)
            {
                string? error = awaiting.Continue();
                if (error is null) _continuedSeq = stageSeq;
                return error;
            }

            if (state.Stage is not (NightStages.Scoreboard or NightStages.Highlights or NightStages.Finale))
                return "There is nothing to continue right now.";

            _continuedSeq = stageSeq;
            _continue.Current.TrySetResult();
            return null;
        }
    }

    public IReadOnlyList<ChatMessage> GetTranscript() => Current is IHasChat chat ? chat.GetTranscript() : [];

    public Task NotifyPresenceChangedAsync() => Current is IWatchesPresence watcher ? watcher.NotifyPresenceChangedAsync() : Task.CompletedTask;
}
