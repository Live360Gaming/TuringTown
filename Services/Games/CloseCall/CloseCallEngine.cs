using System.Globalization;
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
    private readonly IRandomSource _random;
    private readonly EngineKit _kit;
    private CancellationTokenSource _cts => _kit.Lifetime;

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly Dictionary<Guid, int> _points = [];

    // For the Finale: how often each seat was closest, and the closest guess of the game for its question's size.
    private readonly Dictionary<Guid, int> _closest = [];
    private (CloseCallQuestion Question, CloseCallGuess Guess, double Error)? _bullseye;
    private readonly Dictionary<Guid, double> _guesses = [];
    private TaskCompletionSource _signal = GameClock.NewSignal();

    public CloseCallEngine(Room room, IRoomBroadcaster broadcaster, TimeProvider time, CloseCallOptions options, ILogger logger,
        IRandomSource? random = null)
    {
        _room = room;
        _broadcaster = broadcaster;
        _opt = options;
        _kit = new EngineKit(room, broadcaster);
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, CloseCallModule.Id, _cts.Token);
        _logger = logger;
        _random = random ?? CryptoRandomSource.Instance;
    }

    public string GameKey => CloseCallModule.Id;

    public void Cancel() => _kit.Cancel();

    public void Dispose() => _kit.Dispose();

    // ---------------------------------------------------------------- the game

    public async Task<GameResult> PlayAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            IReadOnlyList<CloseCallQuestion> questions = CloseCallQuestions.Pick(_room.ContentPolicy, Math.Max(1, _opt.Questions), _random);
            for (int i = 0; i < questions.Count; i++)
                await RunQuestionAsync(i, questions.Count, questions[i]);

            IReadOnlyList<Standing> standings = Standings();
            TimeSpan podium = TimeSpan.FromSeconds(_opt.PodiumSeconds);
            await _stages.EnterAsync(CloseCallStages.Podium, 0, 0, podium, new CloseCallPodiumData(standings));
            await _clock.WaitAsync(podium);

            lock (_gate)
                return new GameResult(true, standings.Select(s => Award.ForSeat(s.PlayerId, s.Points, "points")).ToArray(), []) with
                {
                    Highlights = _bullseye is { } b
                        ? [new Highlight("Bullseye", b.Question.Text,
                            $"Guessed {b.Guess.Value:0.##} {b.Question.Unit}; the answer was {b.Question.Answer:0.##}", b.Guess.PlayerId)]
                        : [],
                    Accolades = _closest.Select(c => new Accolade("Human calculator", c.Key, c.Value,
                        c.Value == 1 ? "Closest once" : $"Closest {c.Value} times")).ToArray()
                };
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
            // Scored closest first: every guess as close as the first was closest.
            foreach (CloseCallGuess guess in scored.Where(g => g.Off is not null && g.Off == scored[0].Off))
            {
                _closest[guess.PlayerId] = _closest.GetValueOrDefault(guess.PlayerId) + 1;
                double error = guess.Off!.Value / Math.Max(Math.Abs(question.Answer), 1e-9);
                if (_bullseye is null || error < _bullseye.Value.Error) _bullseye = (question, guess, error);
            }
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
            return EngineKit.Standings(seats, _points);
    }

    // ---------------------------------------------------------------- the bots

    private async Task BotGuessAsync(Guid bot, CloseCallQuestion question, TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            if (_random.NextDouble() < _opt.BotSkipChance) return;
            int maxMs = (int)Math.Max(0, Math.Min(_opt.BotMaxDelayMs, stageLength.TotalMilliseconds - 2000));
            await _clock.Delay(GameClock.RandomDelay(Math.Min(_opt.BotMinDelayMs, maxMs), maxMs, _random), ct);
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
    internal static double BotGuess(double answer, double spread, IRandomSource random)
    {
        // Box-Muller: two uniform draws in (0, 1] make one standard normal one.
        double u1 = Math.Max(random.NextDouble(), 1e-9), u2 = random.NextDouble();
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
            PlayerSeat[] required = _kit.RequiredSeats();
            total = required.Length;
            done = required.Count(s => _guesses.ContainsKey(s.Id));
            signal = _signal;
        }

        await _kit.ReportProgressAsync(stageSeq, done, total, signal);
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
        if (!_kit.TryGetHuman(playerId, out _)) return EngineKit.UnknownPlayer;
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
