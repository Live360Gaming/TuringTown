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
public sealed class ShoutOutEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasActions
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

    // Everything below is guarded by _gate.
    private readonly object _gate = new();
    private readonly Dictionary<Guid, int> _points = [];

    // For the Finale: right answers per seat, and the questions nobody got (text, right answer, how many tried).
    private readonly Dictionary<Guid, int> _right = [];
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
    private TaskCompletionSource _signal = GameClock.NewSignal();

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

    // ---------------------------------------------------------------- the game

    public async Task<GameResult> PlayAsync()
    {
        try
        {
            await _broadcaster.RosterChanged(_room);

            // The AI makes up this game's categories, then writes the questions across every one on offer (twice as many
            // as needed), all while the room watches the tutorial, so the vote only picks among them and nobody waits.
            Task<IReadOnlyList<TriviaCategory>> offering = OfferCategoriesAsync();
            Task<IReadOnlyList<TriviaQuestion>> generating = GenerateAsync(offering, Math.Max(1, _opt.Questions) * 2);

            await RunTutorialAsync();
            IReadOnlyList<TriviaCategory> offered = await offering;
            lock (_gate) _offered = offered;
            IReadOnlyList<string> chosen = await RunCategoriesAsync(offered);
            // A question the built-in bank filled in for an AI-made category carries its genre.
            string[] wanted = [.. chosen, .. offered.Where(c => chosen.Contains(c.Id)).Select(TriviaCategories.GenreOf)];
            IReadOnlyList<TriviaQuestion> questions = Order(await generating, wanted, Math.Max(1, _opt.Questions), _random);

            // Each question is read aloud; the next one is made while this one plays, so it is ready when it comes up.
            Task<SpeechClip?> reading = ReadAloudAsync(questions[0]);
            for (int i = 0; i < questions.Count; i++)
            {
                Task<SpeechClip?> now = reading;
                if (i + 1 < questions.Count) reading = ReadAloudAsync(questions[i + 1]);
                await RunQuestionAsync(i, questions.Count, questions[i], doubled: i >= questions.Count - _opt.DoubleQuestions, now);
            }

            await RunResultsAsync();

            lock (_gate)
                return new GameResult(true, _points.Select(p => Award.ForSeat(p.Key, p.Value, "points")).ToArray(), []) with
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

    private async Task RunTutorialAsync()
    {
        TimeSpan max = TimeSpan.FromSeconds(_opt.TutorialMaxSeconds);
        await _stages.EnterAsync(ShoutOutStages.Tutorial, 0, 0, max, null);
        await _clock.WaitAsync(max, _tutorial.Done);
    }

    /// <summary>
    /// The categories to vote on: the ones the AI made up for this room (passing the content filter, never last game's),
    /// topped up with built-in ones, so there are always <see cref="ShoutOutOptions.CategoryChoices"/>.
    /// </summary>
    private async Task<IReadOnlyList<TriviaCategory>> OfferCategoriesAsync()
    {
        int count = Math.Clamp(_opt.CategoryChoices, 2, TriviaCategories.All.Length);
        ContentPolicy policy = _room.ContentPolicy;
        IReadOnlyList<string> recent = _room.RecentTriviaCategories;
        List<TriviaCategory> made = [];
        try
        {
            CategoryRequest request = new(count, _night?.GetOrDefault(NightFacts.RoomEras, []) ?? [], recent, policy);
            foreach (TriviaCategory c in await _trivia.CategoriesAsync(request, _cts.Token))
                if (!recent.Contains(c.Name, StringComparer.OrdinalIgnoreCase) && await _contentFilter.IsAllowedAsync(c.Name, policy, _cts.Token))
                    made.Add(c);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: trivia categories could not be made up, using the built-in ones", _room.Code);
        }

        IReadOnlyList<TriviaCategory> offered = TriviaCategories.Offer(made, count, _random);
        _room.RecentTriviaCategories = offered.Where(c => c.Genre is not null).Select(c => c.Name).ToArray();
        return offered;
    }

    private async Task<IReadOnlyList<TriviaQuestion>> GenerateAsync(Task<IReadOnlyList<TriviaCategory>> offering, int count) =>
        await GenerateAsync(await offering, count);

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

        IReadOnlyList<TriviaQuestion> questions = BuiltInTrivia.Complete(generated, request, _random);
        int kept = questions.Count(generated.Contains);
        if (kept < generated.Count)
            _logger.LogWarning("Room {Room}: {Rejected} of {Total} generated trivia questions were rejected", _room.Code, generated.Count - kept, generated.Count);
        if (generated.Count > 0 && kept < count) AiFallback.Count("trivia_topup");

        List<TriviaQuestion> allowed = [];
        foreach (TriviaQuestion q in questions)
            if (await AllowedAsync(q, policy)) allowed.Add(q);
        return allowed;
    }

    private async Task<bool> AllowedAsync(TriviaQuestion q, ContentPolicy policy)
    {
        foreach (string text in q.Options.Prepend(q.Text))
            if (!await _contentFilter.IsAllowedAsync(text, policy, _cts.Token)) return false;
        return true;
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
            _signal = GameClock.NewSignal();
        }

        TimeSpan duration = TimeSpan.FromSeconds(_opt.CategoriesSeconds);
        await _stages.EnterAsync(ShoutOutStages.Categories, 0, 0, duration, new CategoriesData(offered, _opt.MaxCategoryPicks));
        await UpdateProgressAsync();

        // Bots vote too, so the count of votes says nothing about how many humans there are.
        using CancellationTokenSource stage = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Task[] voters = _room.GetSeats().Where(s => s.IsBot).Select(s => BotCategoryVoteAsync(s.Id, offered, duration, stage.Token)).ToArray();

        await _clock.WaitAsync(duration, CurrentSignal());
        stage.Cancel();
        await Task.WhenAll(voters);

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

    private async Task BotCategoryVoteAsync(Guid bot, IReadOnlyList<TriviaCategory> offered, TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            int maxMs = (int)Math.Max(0, Math.Min(_opt.BotCategoryMaxDelayMs, stageLength.TotalMilliseconds - 2000));
            await _clock.Delay(GameClock.RandomDelay(Math.Min(_opt.BotCategoryMinDelayMs, maxMs), maxMs, _random), ct);
            int picks = 1 + _random.Next(Math.Max(1, _opt.MaxCategoryPicks));
            string[] ids = _random.Shuffled(offered).Take(picks).Select(c => c.Id).ToArray();
            lock (_gate)
            {
                if (_room.State.Stage != ShoutOutStages.Categories) return;
                _categoryVotes[bot] = ids;
            }
            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The vote is over.
        }
    }

    // ---------------------------------------------------------------- a question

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
            // ---- open for buzzing (after a moment to read the first time)
            TimeSpan read = first ? ReadTime(clip, _opt) : TimeSpan.Zero;
            TimeSpan open = TimeSpan.FromSeconds(first ? _opt.BuzzSeconds : _opt.RebuzzSeconds);
            DateTimeOffset opensAt = _clock.UtcNow + read;
            Guid[] outNow;
            lock (_gate)
            {
                _phase = Phase.Open;
                _buzzOpensAt = opensAt;
                _buzzer = null;
                _answer = null;
                _signal = GameClock.NewSignal();
                outNow = _out.ToArray();
            }

            await _stages.EnterAsync(ShoutOutStages.Question, index + 1, attempts.Count, read + open,
                new TriviaQuestionData(index, count, doubled, category, question.Text, options, _clock.ToUnixMs(opensAt), outNow)
                {
                    // Read aloud once, as the question first goes up.
                    Speech = first ? clip?.Id : null
                });

            using (CancellationTokenSource buzzing = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                Task[] bots = _room.GetSeats().Where(s => s.IsBot && !outNow.Contains(s.Id))
                    .Select(s => BotBuzzAsync(s.Id, question, opensAt, plans, buzzing.Token)).ToArray();
                await _clock.WaitAsync(read + open, CurrentSignal());
                buzzing.Cancel();
                await Task.WhenAll(bots);
            }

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
                new TriviaQuestionData(index, count, doubled, category, question.Text, options, _clock.ToUnixMs(opensAt), outNow, who, seat.Alias));

            Task botAnswer = Task.CompletedTask;
            using CancellationTokenSource answering = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            if (seat.IsBot)
                botAnswer = BotAnswerAsync(who, question, options, plans.GetValueOrDefault(who), answerTime, answering.Token);
            await _clock.WaitAsync(answerTime, CurrentSignal());
            answering.Cancel();
            await botAnswer;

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
                lock (_gate) _right[who] = _right.GetValueOrDefault(who) + 1;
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
            return EngineKit.Standings(seats, _points);
    }

    private void AddPoints(Guid player, int points)
    {
        lock (_gate)
            _points[player] = _points.GetValueOrDefault(player) + points;
    }

    // ---------------------------------------------------------------- the bots

    private async Task BotBuzzAsync(Guid bot, TriviaQuestion question, DateTimeOffset opensAt,
        Dictionary<Guid, ShoutOutBotPolicy.BuzzPlan> plans, CancellationToken ct)
    {
        try
        {
            ShoutOutBotPolicy.BuzzPlan plan = _bots.PlanBuzz(bot, question.Difficulty);
            lock (plans) plans[bot] = plan;
            if (plan.BuzzAfter is not { } after) return;

            TimeSpan wait = opensAt - _clock.UtcNow + after;
            if (wait > TimeSpan.Zero) await _clock.Delay(wait, ct);
            TryBuzz(bot, out _);
        }
        catch (OperationCanceledException)
        {
            // Someone else buzzed, or time ran out.
        }
    }

    private async Task BotAnswerAsync(Guid bot, TriviaQuestion question, IReadOnlyList<TriviaOption> options,
        ShoutOutBotPolicy.BuzzPlan plan, TimeSpan limit, CancellationToken ct)
    {
        try
        {
            await _clock.Delay(_bots.AnswerDelay(limit), ct);
            int pick = _bots.PickAnswer(plan.Knows, question.Correct, options.Count);
            TryAnswer(bot, options[pick].Id, out _);
        }
        catch (OperationCanceledException)
        {
            // Out of time: counts as wrong.
        }
    }

    // ---------------------------------------------------------------- buzzing and answering

    /// <summary>Buzzes in. The first buzz while buzzing is open wins; one before it opens locks the player out briefly.</summary>
    private bool TryBuzz(Guid playerId, out string? error)
    {
        DateTimeOffset now = _clock.UtcNow;
        TaskCompletionSource signal;
        bool human;
        lock (_gate)
        {
            error = null;
            if (_buzzer is not null) error = "Someone beat you to it!";
            else if (_phase != Phase.Open || _room.State.Stage != ShoutOutStages.Question) error = "Buzzing is closed.";
            else if (_out.Contains(playerId)) error = "You already had a go at this one.";
            else if (_lockedUntil.TryGetValue(playerId, out DateTimeOffset until) && now < until) error = "Too early! Wait a moment.";
            else if (now < _buzzOpensAt)
            {
                _lockedUntil[playerId] = now.AddMilliseconds(_opt.EarlyBuzzLockoutMs);
                error = "Too early! Wait for the answers.";
            }
            if (error is not null) return false;

            _buzzer = playerId;
            _phase = Phase.Buzzed;
            signal = _signal;
            _signal = GameClock.NewSignal();
            human = _room.TryGetSeat(playerId, out PlayerSeat seat) && !seat.IsBot;
        }

        if (human) _bots.RecordHumanBuzz(now - _buzzOpensAt);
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
            signal = _signal;
        }

        signal.TrySetResult();
        return true;
    }

    // ---------------------------------------------------------------- helpers

    private Task CurrentSignal()
    {
        lock (_gate)
            return _signal.Task;
    }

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
            signal = _signal;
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
