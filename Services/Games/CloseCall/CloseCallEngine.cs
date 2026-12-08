using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Runs one Close Call game: a few estimation questions ("How tall is Mount Everest?"). Everyone types a number on
/// their phone; the closest guesses earn points (<see cref="Score"/>), then the TV shows every guess against the answer.
/// After the last question a podium shows the scores and the game ends: there is no tutorial, no Results screen to
/// continue from and no chat.
///
/// Bots guess like everyone else and are never labelled: a noisy guess around the answer, sent after a human-like
/// pause, and now and then no guess at all. Lock order is engine gate first, then the room's lock. Broadcasts are
/// never sent while a lock is held.
/// </summary>
public sealed class CloseCallEngine : IGameEngine, IHasPause, IHasActions, IKnowsYourTurn, IWatchesPresence
{
    /// <summary>The largest guess taken, either way.</summary>
    public const double MaxGuess = 1e12;

    private readonly Room _room;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly GameStages _stages;
    private readonly CloseCallOptions _opt;
    private readonly ILogger _logger;
    private readonly Func<double> _random;
    private readonly CancellationTokenSource _cts = new();

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly Dictionary<Guid, int> _points = [];
    private readonly Dictionary<Guid, double> _guesses = [];
    private TaskCompletionSource _signal = GameClock.NewSignal();

    internal CloseCallEngine(Room room, IRoomBroadcaster broadcaster, TimeProvider time, CloseCallOptions options, ILogger logger,
        Func<double>? random)
    {
        _room = room;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, CloseCallModule.Id, _cts.Token);
        _logger = logger;
        _random = random ?? (() => RandomNumberGenerator.GetInt32(int.MaxValue) / (double)int.MaxValue);
    }

    public CloseCallEngine(Room room, IRoomBroadcaster broadcaster, TimeProvider time, CloseCallOptions options, ILogger logger)
        : this(room, broadcaster, time, options, logger, null)
    {
    }

    public string GameKey => CloseCallModule.Id;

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

    // ---------------------------------------------------------------- the game

    public async Task<GameResult> PlayAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            IReadOnlyList<CloseCallQuestion> questions = CloseCallQuestions.Pick(_room.ContentPolicy, Math.Max(1, _opt.Questions));
            for (int i = 0; i < questions.Count; i++)
                await RunQuestionAsync(i, questions.Count, questions[i]);

            IReadOnlyList<Standing> standings = Standings();
            TimeSpan podium = TimeSpan.FromSeconds(_opt.PodiumSeconds);
            await _stages.EnterAsync(CloseCallStages.Podium, 0, 0, podium, new CloseCallPodiumData(standings));
            await _clock.WaitAsync(podium);

            return new GameResult(true, standings.Select(s => Award.ForSeat(s.PlayerId, s.Points, "points")).ToArray(), []);
        }
        catch (OperationCanceledException)
        {
            // The room was closed.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Close Call in room {Room} failed", _room.Code);
        }

        return GameResult.Failed;
    }

    private async Task RunQuestionAsync(int index, int count, CloseCallQuestion question)
    {
        lock (_gate)
        {
            _guesses.Clear();
            _signal = GameClock.NewSignal();
        }

        TimeSpan duration = TimeSpan.FromSeconds(_opt.GuessSeconds);
        await _stages.EnterAsync(CloseCallStages.Guess, index + 1, 0, duration, new CloseCallGuessData(index, count, question.Text, question.Unit));
        await UpdateProgressAsync();

        using (CancellationTokenSource guessing = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
        {
            Task[] bots = _room.GetSeats().Where(s => s.IsBot).Select(s => BotGuessAsync(s.Id, question, duration, guessing.Token)).ToArray();
            await _clock.WaitAsync(duration, CurrentSignal());
            guessing.Cancel();
            await Task.WhenAll(bots);
        }

        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        CloseCallGuess[] scored;
        lock (_gate)
        {
            scored = Score(question.Answer, seats.Select(s => (s.Id, s.Alias ?? "", _guesses.TryGetValue(s.Id, out double v) ? v : (double?)null)), _opt);
            foreach (CloseCallGuess guess in scored)
                _points[guess.PlayerId] = _points.GetValueOrDefault(guess.PlayerId) + guess.Points;
        }

        TimeSpan show = TimeSpan.FromSeconds(_opt.SpreadSeconds);
        await _stages.EnterAsync(CloseCallStages.Spread, index + 1, 0, show,
            new CloseCallSpreadData(index, count, question.Text, question.Unit, question.Answer, scored, Standings().Take(3).ToArray()));
        await _clock.WaitAsync(show);
    }

    /// <summary>
    /// Scores one question: the closest guess gets <see cref="CloseCallOptions.FirstPoints"/>, the next
    /// <see cref="CloseCallOptions.SecondPoints"/>, then <see cref="CloseCallOptions.ThirdPoints"/>. Equal distances share
    /// a place, and the place after them is skipped (two firsts, then a third). A guess that is exactly right also earns
    /// <see cref="CloseCallOptions.ExactBonus"/>. No guess scores nothing. Returned closest first, then the seats that did
    /// not guess, by alias.
    /// </summary>
    internal static CloseCallGuess[] Score(double answer, IEnumerable<(Guid Id, string Alias, double? Value)> guesses, CloseCallOptions options)
    {
        int[] placePoints = [options.FirstPoints, options.SecondPoints, options.ThirdPoints];
        var made = guesses.Where(g => g.Value is not null)
            .Select(g => (g.Id, g.Alias, Value: g.Value!.Value, Off: Math.Abs(g.Value!.Value - answer)))
            .OrderBy(g => g.Off).ThenBy(g => g.Alias, StringComparer.Ordinal)
            .ToArray();

        List<CloseCallGuess> scored = [];
        for (int i = 0; i < made.Length; i++)
        {
            int place = i;
            while (place > 0 && made[place - 1].Off == made[i].Off) place--;
            int points = place < placePoints.Length ? placePoints[place] : 0;
            if (made[i].Off == 0) points += options.ExactBonus;
            scored.Add(new CloseCallGuess(made[i].Id, made[i].Alias, made[i].Value, made[i].Off, points));
        }

        HashSet<Guid> guessed = made.Select(g => g.Id).ToHashSet();
        scored.AddRange(guesses.Where(g => !guessed.Contains(g.Id)).OrderBy(g => g.Alias, StringComparer.Ordinal)
            .Select(g => new CloseCallGuess(g.Id, g.Alias, null, null, 0)));
        return scored.ToArray();
    }

    private IReadOnlyList<Standing> Standings()
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        lock (_gate)
            return seats.Select(s => new Standing(s.Id, s.Alias, _points.GetValueOrDefault(s.Id)))
                .OrderByDescending(s => s.Points).ThenBy(s => s.Alias, StringComparer.Ordinal).ToArray();
    }

    // ---------------------------------------------------------------- the bots

    private async Task BotGuessAsync(Guid bot, CloseCallQuestion question, TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            if (_random() < _opt.BotSkipChance) return;
            int maxMs = (int)Math.Max(0, Math.Min(_opt.BotMaxDelayMs, stageLength.TotalMilliseconds - 2000));
            await _clock.Delay(GameClock.RandomDelay(Math.Min(_opt.BotMinDelayMs, maxMs), maxMs), ct);
            TryGuess(bot, BotGuess(question.Answer, _opt.BotSpread, _random));
            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // Guessing is over.
        }
    }

    /// <summary>
    /// A bot's guess: the answer times e^(spread × a normal draw), rounded the way a person would type it (whole numbers
    /// for a whole-number answer, otherwise one decimal).
    /// </summary>
    internal static double BotGuess(double answer, double spread, Func<double> random)
    {
        // Box-Muller: two uniform draws in (0, 1] make one standard normal one.
        double u1 = Math.Max(random(), 1e-9), u2 = random();
        double normal = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        double guess = answer * Math.Exp(spread * normal);
        return answer == Math.Floor(answer) ? Math.Round(guess) : Math.Round(guess, 1);
    }

    // ---------------------------------------------------------------- guessing

    private bool TryGuess(Guid playerId, double value)
    {
        lock (_gate)
        {
            if (_room.State.Stage != CloseCallStages.Guess) return false;
            _guesses[playerId] = value;
            return true;
        }
    }

    private Task CurrentSignal()
    {
        lock (_gate)
            return _signal.Task;
    }

    /// <summary>The guessing progress (humans who are here, and every bot), ending the stage once everyone has guessed.</summary>
    private async Task UpdateProgressAsync()
    {
        int done, total;
        long stageSeq;
        TaskCompletionSource signal;
        lock (_gate)
        {
            if (_room.State.Stage != CloseCallStages.Guess) return;
            stageSeq = _room.StageSeq;
            PlayerSeat[] required = _room.GetSeats().Where(s => s.IsBot || s.Connected).ToArray();
            total = required.Length;
            done = required.Count(s => _guesses.ContainsKey(s.Id));
            signal = _signal;
        }

        await _broadcaster.Progress(_room, new ProgressInfo(stageSeq, done, total));
        if (done >= total) signal.TrySetResult();
    }

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    public IReadOnlyList<GameActionSpec> Actions => CloseCallActions.All;

    /// <summary>Applies a checked action (see <see cref="GameActionRouter"/>); bots guess through <see cref="TryGuess"/>.</summary>
    public async Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct) =>
        (command.Action, payload) switch
        {
            (CloseCallActions.Guess, CloseCallActions.GuessPayload p) => await GuessAsync(command.Actor.Seat ?? Guid.Empty, p.Value),
            _ => GameActionRouter.NotPartOfThisGame
        };

    /// <summary>A player's guess. They can change it until guessing ends.</summary>
    public async Task<string?> GuessAsync(Guid playerId, double? value)
    {
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot) return "Unknown player.";
        if (_clock.IsPaused) return "The game is paused.";
        if (value is not { } number || !double.IsFinite(number)) return "Type a number.";
        if (Math.Abs(number) > MaxGuess) return "That number is too big.";
        if (!TryGuess(playerId, number)) return "Guessing is closed.";

        await UpdateProgressAsync();
        return null;
    }

    public bool IsPaused => _clock.IsPaused;

    public Task<string?> SetPausedAsync(bool paused) => _stages.SetPausedAsync(paused);

    public Task NotifyPresenceChangedAsync() => UpdateProgressAsync();

    /// <remarks>Guess: <see cref="Models.YourTurn.Choice"/> is the number sent, so a phone that comes back shows it.</remarks>
    public YourTurn? YourTurn(Guid playerId, long stageSeq)
    {
        lock (_gate)
        {
            if (_room.State.Stage != CloseCallStages.Guess) return null;
            return _guesses.TryGetValue(playerId, out double value)
                ? new YourTurn(stageSeq, true, value.ToString(CultureInfo.InvariantCulture))
                : new YourTurn(stageSeq, false);
        }
    }
}
