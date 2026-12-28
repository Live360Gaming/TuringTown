using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

/// <summary>
/// Runs one Shout Out game: the room votes for trivia categories, then answers questions buzz-in style. The first to
/// buzz picks an answer; a wrong one costs points and reopens the question for everyone else. The last few questions are
/// worth double. See docs/shout-out.md.
///
/// Bots play like everyone else and are never labelled; when and how well they buzz is decided here
/// (<see cref="ShoutOutBotPolicy"/>), not by a model. Lock order is engine gate first, then the room's lock. Broadcasts
/// are never sent while a lock is held.
/// </summary>
public sealed partial class ShoutOutEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasActions, IPreparesContent
{
    private enum Phase
    {
        None,
        Open,
        Buzzed
    }

    private readonly Room _room;
    private readonly ITriviaGenerator _trivia;
    private readonly ISpeechSynthesizer _speech;
    private readonly IContentFilter _contentFilter;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly GameStages _stages;
    private readonly ShoutOutOptions _opt;
    private readonly ShoutOutBotPolicy _bots;
    private readonly ILogger _logger;
    private readonly NightContext? _night;
    private readonly IRandomSource _random;
    private readonly EngineKit _kit;
    private CancellationTokenSource _cts => _kit.Lifetime;

    // The AI's categories and the questions for them, and how many the AI wrote (each set before its task completes).
    private Task<IReadOnlyList<TriviaCategory>>? _offering;
    private Task<IReadOnlyList<TriviaQuestion>>? _writing;
    private int _aiCategories;
    private int _aiQuestions;
    // The vote started on built-in categories, so the questions for the AI's are not written any more.
    private volatile bool _offerTooLate;

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly SeatPoints _points = new();

    // For the Finale: right answers per seat, and the questions nobody got (text, right answer, how many tried).
    private readonly SeatPoints _right = new();
    private readonly List<(string Text, string Answer, int Tries)> _stumpers = [];
    private IReadOnlyList<TriviaCategory> _offered = [];
    private readonly Dictionary<Guid, string[]> _categoryVotes = [];
    private Phase _phase;
    private DateTimeOffset _buzzOpensAt;
    private readonly HashSet<Guid> _out = [];
    private readonly Dictionary<Guid, DateTimeOffset> _lockedUntil = [];
    private Guid? _buzzer;
    private string? _answer;
    private IReadOnlyList<TriviaOption> _options = [];
    private readonly StageSignal _signal = new();

    private readonly TutorialGate _tutorial;
    private readonly ContinueGate _results;

    public ShoutOutEngine(
        Room room,
        ITriviaGenerator trivia,
        IContentFilter contentFilter,
        IRoomBroadcaster broadcaster,
        TimeProvider time,
        ShoutOutOptions options,
        ILogger logger,
        NightContext? night = null,
        IRandomSource? random = null,
        ISpeechSynthesizer? speech = null)
    {
        _random = random ?? CryptoRandomSource.Instance;
        _speech = speech ?? new NoSpeech();
        _room = room;
        _kit = new EngineKit(room, broadcaster);
        _trivia = trivia;
        _contentFilter = contentFilter;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _stages = new GameStages(room, broadcaster, _clock, ShoutOutModule.Id, _cts.Token);
        _tutorial = new TutorialGate(room, broadcaster, ShoutOutModule.Id, ShoutOutStages.Tutorial);
        _results = new ContinueGate(room, ShoutOutStages.Results);
        _bots = new ShoutOutBotPolicy(options, _random);
        _logger = logger;
        _night = night;
    }

    public string GameKey => ShoutOutModule.Id;

    public void Cancel() => _kit.Cancel();

    public void Dispose() => _kit.Dispose();

    /// <summary>The AI's categories, then the questions for them, written while the room is still elsewhere.</summary>
    public void Prepare()
    {
        if (_offering is not null) return;
        _offering = EngineKit.Observed(OfferCategoriesAsync());
        _writing = EngineKit.Observed(WriteForOfferAsync(_offering));

        // The questions for the AI's own categories, unless the vote has started without them.
        async Task<IReadOnlyList<TriviaQuestion>> WriteForOfferAsync(Task<IReadOnlyList<TriviaCategory>> offering)
        {
            IReadOnlyList<TriviaCategory> made = await offering;
            return _offerTooLate ? [] : await GenerateAsync(made, QuestionCount * 2);
        }
    }

    private int QuestionCount => Math.Max(1, _opt.Questions);

    // ---------------------------------------------------------------- the game

    public async Task<GameResult> PlayAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            // The AI makes up this game's categories, then writes the questions across every one on offer (twice as many
            // as needed), before the game or, at the latest, during the opening and the category vote. A slow AI does not hold
            // the room up: the vote starts on built-in categories, and the questions on built-in ones until the AI's are ready.
            int total = QuestionCount;
            Prepare();
            Task<IReadOnlyList<TriviaCategory>> offering = _offering!;
            Task<IReadOnlyList<TriviaQuestion>> generating = _writing!;

            await _tutorial.RunAsync(_stages, _clock, TimeSpan.FromSeconds(_opt.TutorialMaxSeconds));
            IReadOnlyList<TriviaCategory> offered;
            bool made = await _clock.ContentReadyAsync(offering, _night);
            if (made) offered = await offering;
            else
            {
                _offerTooLate = true;
                offered = TriviaCategories.Offer([], CategoryCount, _random);
                generating = EngineKit.Observed(GenerateAsync(offered, total * 2));
            }
            ContentLog.Report(_logger, _room.Code, "Shout Out categories", _night, made, made ? _aiCategories : 0, offered.Count);
            lock (_gate) _offered = offered;
            IReadOnlyList<string> chosen = await RunCategoriesAsync(offered);
            // A question the built-in bank filled in for an AI-made category carries its genre.
            string[] wanted = [.. chosen, .. offered.Where(c => chosen.Contains(c.Id)).Select(TriviaCategories.GenreOf)];
            bool generated = await _clock.ContentReadyAsync(generating, _night);
            ContentLog.Report(_logger, _room.Code, "Shout Out questions", _night, generated, generated ? _aiQuestions : 0, total);
            List<TriviaQuestion> questions =
                [.. Order(generated ? await generating : await CompleteAsync([], offered, total * 2), wanted, total, _random)];

            // Each question is read aloud; the next one is made while this one plays, so it is ready when it comes up.
            Task<SpeechClip?> reading = ReadAloudAsync(questions[0]);
            for (int i = 0; i < questions.Count; i++)
            {
                Task<SpeechClip?> now = reading;
                if (!generated && generating.IsCompleted)
                {
                    generated = true;
                    UseFrom(i + 1, await generating);
                    ContentLog.ReportLate(_logger, _room.Code, "Shout Out questions", _night, _aiQuestions);
                }
                if (i + 1 < questions.Count) reading = ReadAloudAsync(questions[i + 1]);
                await RunQuestionAsync(i, questions.Count, questions[i], doubled: i >= questions.Count - _opt.DoubleQuestions, now);
            }

            await RunResultsAsync();

            // The AI's questions came in mid-game: they take over from question `from` on.
            void UseFrom(int from, IReadOnlyList<TriviaQuestion> late)
            {
                HashSet<string> asked = questions.Take(from).Select(q => q.Text).ToHashSet();
                int left = questions.Count - from;
                IReadOnlyList<TriviaQuestion> rest = Order(late.Where(q => !asked.Contains(q.Text)).ToArray(), wanted, left, _random);
                if (rest.Count < left) return;
                questions.RemoveRange(from, left);
                questions.AddRange(rest);
            }

            lock (_gate)
                return new GameResult(true, _points.Awards("points"), []) with
                {
                    // The question that beat the most buzzers (or, if all were beaten, none), and who knew the most.
                    Highlights = _stumpers.OrderByDescending(s => s.Tries).Take(1)
                        .Select(s => new Highlight("Stumped the room", s.Text,
                            $"It was {s.Answer}{(s.Tries > 0 ? $" ({(s.Tries == 1 ? "1 wrong buzz" : $"{s.Tries} wrong buzzes")})" : "")}"))
                        .ToArray(),
                    Accolades = _right.Select(r => new Accolade("Trivia brain", r.Key, r.Value, r.Value == 1 ? "1 right answer" : $"{r.Value} right answers"))
                        .ToArray()
                };
        }
        catch (OperationCanceledException)
        {
            // The room was closed.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shout Out in room {Room} failed", _room.Code);
        }

        return GameResult.Failed;
    }

    private int CategoryCount => Math.Clamp(_opt.CategoryChoices, 2, TriviaCategories.All.Length);

    /// <summary>
    /// The categories to vote on: the ones the AI made up for this room (passing the content filter, never last game's),
    /// topped up with built-in ones, so there are always <see cref="ShoutOutOptions.CategoryChoices"/>.
    /// </summary>
    private async Task<IReadOnlyList<TriviaCategory>> OfferCategoriesAsync()
    {
        int count = CategoryCount;
        ContentPolicy policy = _room.ContentPolicy;
        ShoutOutRoomMemory memory = _room.GameMemory<ShoutOutRoomMemory>(GameKey);
        IReadOnlyList<string> recent = memory.RecentCategories;
        List<TriviaCategory> made = [];
        try
        {
            CategoryRequest request = new(count, _night?.GetOrDefault(NightFacts.RoomEras, []) ?? [], recent, policy);
            foreach (TriviaCategory c in await _trivia.CategoriesAsync(request, _cts.Token))
                if (!recent.Contains(c.Name, StringComparer.OrdinalIgnoreCase) && await _contentFilter.IsGameContentAllowedAsync(c.Name, policy, _cts.Token))
                    made.Add(c);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: trivia categories could not be made up, using the built-in ones", _room.Code);
        }

        IReadOnlyList<TriviaCategory> offered = TriviaCategories.Offer(made, count, _random);
        _aiCategories = offered.Count(made.Contains);
        memory.RecentCategories = offered.Where(c => c.Genre is not null).Select(c => c.Name).ToArray();
        return offered;
    }

    /// <summary>Questions from the generator (validated, topped up from the built-in bank), each passing the content filter.</summary>
    private async Task<IReadOnlyList<TriviaQuestion>> GenerateAsync(IReadOnlyList<TriviaCategory> categories, int count)
    {
        ContentPolicy policy = _room.ContentPolicy;
        TriviaRequest request = new(categories, _night?.GetOrDefault(NightFacts.RoomEras, []) ?? [], count, policy);
        IReadOnlyList<TriviaQuestion> generated;
        try
        {
            generated = await _trivia.GenerateAsync(request, _cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: trivia could not be generated, using the built-in questions", _room.Code);
            generated = [];
        }

        return await CompleteAsync(generated, categories, count);
    }

    /// <summary>
    /// The usable ones of <paramref name="generated"/> topped up from the built-in bank to <paramref name="count"/>, each
    /// passing the content filter. With none generated, it is all built-in.
    /// </summary>
    private async Task<IReadOnlyList<TriviaQuestion>> CompleteAsync(
        IReadOnlyList<TriviaQuestion> generated, IReadOnlyList<TriviaCategory> categories, int count)
    {
        ContentPolicy policy = _room.ContentPolicy;
        TriviaRequest request = new(categories, _night?.GetOrDefault(NightFacts.RoomEras, []) ?? [], count, policy);
        IReadOnlyList<TriviaQuestion> questions = BuiltInTrivia.Complete(generated, request, _random);
        int kept = questions.Count(generated.Contains);
        if (generated.Count > 0) _aiQuestions = kept;
        if (kept < generated.Count)
            _logger.LogWarning("Room {Room}: {Rejected} of {Total} generated trivia questions were rejected", _room.Code, generated.Count - kept, generated.Count);
        if (generated.Count > 0 && kept < count) AiFallback.Count("trivia_topup");

        // Each question and its options, a few checks at a time (about a hundred texts when the service is on).
        return await _contentFilter.WhereAllowedAsync(questions, q => q.Options.Prepend(q.Text), policy, _cts.Token, gameContent: true);
    }

    /// <summary>The chosen categories' questions first, then the rest, spread so one category does not come in a run.</summary>
    internal static IReadOnlyList<TriviaQuestion> Order(IReadOnlyList<TriviaQuestion> questions, IReadOnlyList<string> chosen, int count,
        IRandomSource? random = null)
    {
        random ??= CryptoRandomSource.Instance;
        TriviaQuestion[] picked = random.Shuffled(questions)
            .OrderBy(q => chosen.Contains(q.CategoryId) ? 0 : 1)
            .Take(count).ToArray();

        // Round-robin over the categories, so the same category rarely comes twice in a row.
        return random.Shuffled(picked.GroupBy(q => q.CategoryId).SelectMany(g => g.Select((q, i) => (q, i))))
            .OrderBy(x => x.i)
            .Select(x => x.q).ToArray();
    }

    // ---------------------------------------------------------------- categories

    private async Task<IReadOnlyList<string>> RunCategoriesAsync(IReadOnlyList<TriviaCategory> offered)
    {
        lock (_gate)
        {
            _categoryVotes.Clear();
            _signal.Reset();
        }

        TimeSpan duration = TimeSpan.FromSeconds(_opt.CategoriesSeconds);
        await _stages.EnterAsync(ShoutOutStages.Categories, 0, 0, duration, new CategoriesData(offered, _opt.MaxCategoryPicks));
        await UpdateProgressAsync();

        // Bots vote too, so the count of votes says nothing about how many humans there are.
        await _clock.RunStageAsync(duration, _signal.Task,
            ct => _room.GetSeats().Where(s => s.IsBot).Select(s => BotCategoryVoteAsync(s.Id, offered, duration, ct)));

        lock (_gate)
        {
            // The two most picked (ties broken at random), plus one wildcard, so every game has some variety.
            Dictionary<string, int> counts = offered.ToDictionary(c => c.Id, c => _categoryVotes.Values.Count(v => v.Contains(c.Id)));
            string[] top = _random.Shuffled(counts).OrderByDescending(c => c.Value)
                .Select(c => c.Key).Take(2).ToArray();
            string[] rest = offered.Select(c => c.Id).Except(top).ToArray();
            return rest.Length == 0 ? top : [.. top, _random.Pick(rest)];
        }
    }

    private async Task RunResultsAsync()
    {
        TimeSpan duration = TimeSpan.FromSeconds(_opt.ResultsSeconds);
        await _stages.EnterAsync(ShoutOutStages.Results, 0, 0, duration, new ShoutOutResultsData(Standings()));
        await _clock.WaitAsync(duration, _results.Done);
    }

    private IReadOnlyList<Standing> Standings()
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        lock (_gate)
            return _points.Standings(seats);
    }

    private void AddPoints(Guid player, int points)
    {
        lock (_gate)
            _points.Add(player, points);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The category vote's progress (humans who are here, and every bot), ending it once everyone has voted.</summary>
    private async Task UpdateProgressAsync()
    {
        int done, total;
        long stageSeq;
        TaskCompletionSource signal;
        lock (_gate)
        {
            if (_room.State.Stage != ShoutOutStages.Categories) return;
            stageSeq = _room.StageSeq;
            PlayerSeat[] required = _kit.RequiredSeats();
            total = required.Length;
            done = required.Count(s => _categoryVotes.ContainsKey(s.Id));
            signal = _signal.Current;
        }

        await _kit.ReportProgressAsync(stageSeq, done, total, signal);
    }

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    public IReadOnlyList<GameActionSpec> Actions => ShoutOutActions.All;

    /// <summary>Applies a checked action (see <see cref="GameActionRouter"/>) with the methods below; bots call those directly.</summary>
    public async Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct)
    {
        Guid seat = command.Actor.Seat ?? Guid.Empty;
        return (command.Action, payload) switch
        {
            (ShoutOutActions.Categories, ShoutOutActions.CategoriesPayload p) => await VoteCategoriesAsync(seat, p.CategoryIds),
            (ShoutOutActions.Buzz, _) => Buzz(seat),
            (ShoutOutActions.Answer, ShoutOutActions.AnswerPayload p) => Answer(seat, p.OptionId),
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

    /// <remarks>Categories: <see cref="Models.YourTurn.Answers"/> are the picked category ids. Buzzes are public already.</remarks>
    public YourTurn? YourTurn(Guid playerId, long stageSeq)
    {
        lock (_gate)
        {
            if (_room.State.Stage != ShoutOutStages.Categories) return null;
            return _categoryVotes.TryGetValue(playerId, out string[]? ids)
                ? new YourTurn(stageSeq, true, Answers: ids.ToArray())
                : new YourTurn(stageSeq, false);
        }
    }

    /// <summary>A player picks up to <see cref="ShoutOutOptions.MaxCategoryPicks"/> categories. They can change them until the vote ends.</summary>
    public async Task<string?> VoteCategoriesAsync(Guid playerId, IReadOnlyList<string>? categoryIds)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_clock.IsPaused) return "The game is paused.";
        string[] ids = (categoryIds ?? []).Distinct().ToArray();
        if (ids.Length is 0) return "Pick at least one category.";
        if (ids.Length > _opt.MaxCategoryPicks) return $"Pick up to {_opt.MaxCategoryPicks}.";

        lock (_gate)
        {
            if (_room.State.Stage != ShoutOutStages.Categories) return "The category vote is over.";
            if (ids.Any(id => _offered.All(c => c.Id != id))) return "Pick from the categories shown.";
            _categoryVotes[playerId] = ids;
        }

        await UpdateProgressAsync();
        return null;
    }

    public string? Buzz(Guid playerId)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_clock.IsPaused) return "The game is paused.";
        return TryBuzz(playerId, out string? error) ? null : error;
    }

    public string? Answer(Guid playerId, string? optionId)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (_clock.IsPaused) return "The game is paused.";
        return TryAnswer(playerId, optionId, out string? error) ? null : error;
    }
}

/// <summary>What Shout Out keeps about a room between its plays (<see cref="Room.GameMemory{T}"/>).</summary>
internal sealed class ShoutOutRoomMemory
{
    /// <summary>The made-up categories this room was last offered, so the AI makes up different ones next time.</summary>
    public IReadOnlyList<string> RecentCategories { get; set; } = [];
}
