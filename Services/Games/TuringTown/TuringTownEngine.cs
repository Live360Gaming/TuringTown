using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

/// <summary>
/// Runs one Turing Town game for a room: a short hook, then every round everyone answers one prompt (Writing), the answers
/// go up with no names and each player picks the ones they think an AI wrote, one or two of them, and locks in (Lineup, with a
/// chat from the second round on), and the room sees which were the AI's (Reveal). The sooner a right pick is locked in, the more it pays. The last
/// round's most-picked card decides who wins; Results then shows who wrote what. The rounds are in
/// <c>TuringTownEngine.Rounds.cs</c> and the points in <see cref="CardScoring"/>.
///
/// Two secrets never leave the server before Results: who is a bot, and who wrote which card. A player is told their own
/// card alone (<see cref="YourTurn"/>).
/// Lock order is always engine gate first, then the room's lock (the room never calls back into the engine).
/// Broadcasts are never sent while a lock is held.
/// </summary>
public sealed partial class TuringTownEngine : IGameEngine, IHasPause, IHasTutorial, IAwaitsContinue, IWatchesPresence, IKnowsYourTurn, IHasChat, IRevealsSeats, IPreparesContent
{
    private sealed class ContentUnavailableException : Exception { }

    private readonly Room _room;
    private readonly IBotAgent _agent;
    private readonly IShowHost _host;
    private readonly IGameArchive _archive;
    private readonly IRandomSource _random;
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly IContentFilter _contentFilter;
    private readonly IRoomBroadcaster _broadcaster;
    private readonly GameClock _clock;
    private readonly ChatLog _chat;
    private readonly BotMoods _moods;
    private readonly TuringTownOptions _opt;
    private readonly ILogger _logger;
    private readonly NightContext? _night;
    private readonly EngineKit _kit;
    private CancellationTokenSource _cts => _kit.Lifetime;

    // Writes stages to the room and pauses or resumes the game, never out of order.
    private readonly GameStages _stages;

    private readonly TutorialGate _tutorial;
    private readonly ContinueGate _results;
    private Task _archiveTask = Task.CompletedTask;
    private Task<IReadOnlyList<string>>? _planned;

    // Everything the partials keep about the game is guarded by _gate.
    private readonly object _gate = new();
    private readonly HashSet<Guid> _unmasked = [];

    public TuringTownEngine(
        Room room,
        IBotAgent agent,
        IShowHost host,
        IGameArchive archive,
        IContentFilter contentFilter,
        IRoomBroadcaster broadcaster,
        TimeProvider time,
        TuringTownOptions options,
        ILogger logger,
        NightContext? night = null,
        IRandomSource? random = null)
    {
        _random = random ?? CryptoRandomSource.Instance;
        _host = host;
        _room = room;
        _kit = new EngineKit(room, broadcaster);
        _agent = agent;
        _archive = archive;
        _contentFilter = contentFilter;
        _broadcaster = broadcaster;
        _opt = options;
        _clock = new GameClock(time, _cts.Token);
        _moods = new BotMoods(() => _clock.UtcNow);
        _stages = new GameStages(room, broadcaster, _clock, TuringTownModule.Id, _cts.Token);
        _tutorial = new TutorialGate(room, broadcaster, TuringTownModule.Id, TuringTownStages.Tutorial);
        _results = new ContinueGate(room, TuringTownStages.Results);
        _chat = new ChatLog(options.TranscriptLimit, options.ChatMinIntervalMs);
        _logger = logger;
        _night = night;
        _present = ConnectedHumans();
        _aiCards = PlanAiCards(options.Rounds, options.TwoAiRoundPercent, _random);
    }

    /// <summary>
    /// Always 2 bots, so that any round can have one or two AI's cards (see <see cref="WritingBots"/>).
    /// </summary>
    public static int BotCountFor(int humans) => CardScoring.MostAiCards;

    /// <summary>Identifies this game in the bots' keys, for tests.</summary>
    internal Guid GameId => _gameId;

    public string GameKey => TuringTownModule.Id;

    /// <summary>
    /// Stops the game early (the host closed the room). <see cref="PlayAsync"/> winds down and returns a failed result.
    /// </summary>
    public void Cancel() => _kit.Cancel();

    public void Dispose() => _kit.Dispose();

    /// <summary>The prompts, written while the room is still elsewhere (they depend on nothing but the tone).</summary>
    public void Prepare() => _planned ??= EngineKit.Observed(PlanPromptsAsync());

    // ---------------------------------------------------------------- the game loop

    public async Task<GameResult> PlayAsync()
    {
        Side? won = null;
        // The engine may have been made a whole game ago: whoever left since then was never in this one.
        lock (_gate) _present = ConnectedHumans();
        try
        {
            await _broadcaster.RosterChanged(_room);

            // The prompts are written before the game or, at the latest, during the hook. A slow AI does not hold the room up: a
            // round whose prompt is not ready is played on a built-in one, and the AI's come in from the next round.
            Prepare();
            Task<IReadOnlyList<string>> planned = _planned!;
            Task<string?> last = Task.FromResult<string?>(null);
            await _tutorial.RunAsync(_stages, _clock, TimeSpan.FromSeconds(_opt.TutorialMaxSeconds));
            bool ready = await _clock.ContentReadyAsync(planned, _night);
            ContentLog.Report(_logger, _room.Code, "Turing Town prompts", _night, ready, ready ? (await planned).Count : 0, _opt.Rounds);

            Side winner = Side.Ai;
            bool skipped = false;
            for (int round = 1; round <= _opt.Rounds; round++)
            {
                if (!ready && planned.IsCompletedSuccessfully)
                {
                    ready = true;
                    ContentLog.ReportLate(_logger, _room.Code, "Turing Town prompts", _night, (await planned).Count);
                }
                await RunWritingAsync(round, await NextPromptAsync(planned, round == _opt.Rounds ? last : null), skipped);

                // The host writes the last prompt from everything the room wrote, while it plays the round before.
                if (round == _opt.Rounds - 1) last = LastPromptAsync();

                // Too few people wrote anything for a pick to mean something, so the round is over.
                skipped = !DealCards(round);
                if (skipped) continue;
                await RunLineupAsync(round);
                winner = await RunRevealAsync(round);
            }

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
        }

        if (won is null) return GameResult.Failed;
        lock (_gate)
        {
            // The winning side's bonus, what each player earned, and what the AI team earned from the misses. What the
            // Saboteur earned the AI is a side award too, so no one's standings point at them.
            List<Award> awards = [Award.ForTeam(won.Value, _opt.WinPoints ?? TuringTownOptions.DefaultWinPoints, "won Turing Town"), .. _points.Awards("spotting the AI")];
            if (_aiPoints != 0) awards.Add(Award.ForTeam(Side.Ai, _aiPoints, "blending in"));
            if (_saboteurPoints != 0) awards.Add(Award.ForTeam(Side.Ai, _saboteurPoints, "the Saboteur"));
            return new GameResult(true, awards, GetUnmasked()) { Highlights = FinaleHighlights(), Accolades = FinaleAccolades() };
        }
    }

    private static string Picks(int n) => n == 1 ? "1 pick" : $"{n} picks";

    /// <summary>The human answer the room most took for the AI's, for the Finale (under the lock).</summary>
    private Highlight[] FinaleHighlights() =>
        _played.SelectMany(r => r.Cards.Where(c => !c.WasAi).Select(c => (r.Prompt, Card: c, Picks: r.Score.Picks[c.Id])))
            .Where(x => x.Picks > 0)
            .OrderByDescending(x => x.Picks)
            .Take(1)
            .Select(x => new Highlight("Framed", $"“{x.Card.Text}”", $"A real person's answer to “{x.Prompt}” ({Picks(x.Picks)} as the AI's)", x.Card.Author))
            .ToArray();

    /// <summary>
    /// The Finale's awards from this game (under the lock): whose cards were picked most, and the bot whose were picked
    /// least. Roles are public by the Finale, which is the only place they are shown.
    /// </summary>
    private Accolade[] FinaleAccolades()
    {
        if (_played.Count == 0) return [];
        IEnumerable<Accolade> suspected = _suspicion.Where(s => s.Value > 0)
            .Select(s => new Accolade("Most suspected", s.Key, s.Value, $"{Picks(s.Value)} against their answers"));
        IEnumerable<Accolade> disguised = _room.GetSeats().Where(s => s.IsBot)
            .Select(s => new Accolade("Master of disguise", s.Id, -_suspicion[s.Id], $"An AI whose answers drew only {Picks(_suspicion[s.Id])}"));
        return [.. suspected, .. disguised];
    }

    // ---------------------------------------------------------------- the prompts

    /// <summary>The host's prompts that pass the checks, or none when it could not write any.</summary>
    private async Task<IReadOnlyList<string>> PlanPromptsAsync()
    {
        try
        {
            IReadOnlyList<string> written = await _host.PlanAsync(new ShowRequest(_room.ContentPolicy, _opt.Rounds), _cts.Token);
            List<string> usable = [];
            foreach (string prompt in written)
                if (await UsablePromptAsync(prompt)) usable.Add(prompt);
            return usable;
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: the prompts could not be written, using built-in ones", _room.Code);
            return [];
        }
    }

    /// <summary>A last prompt that follows from what the room wrote so far, or null.</summary>
    private async Task<string?> LastPromptAsync()
    {
        string[] answers;
        lock (_gate)
            answers = _random.Shuffled(_played.SelectMany(r => r.Cards.Select(c => c.Text)).Concat(_answers.Values));
        try
        {
            string? prompt = await _host.TopicAsync(new TopicRequest(_room.ContentPolicy, answers), _cts.Token);
            return prompt is not null && await UsablePromptAsync(prompt) ? prompt : null;
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Room {Room}: the last prompt could not be written", _room.Code);
            return null;
        }
    }

    private async Task<bool> UsablePromptAsync(string prompt)
    {
        if (TownPrompts.Problem(prompt) is { } problem)
        {
            AiFallback.Count("town_prompt_validation");
            _logger.LogWarning("Room {Room}: a Turing Town prompt was rejected: {Problem}", _room.Code, problem);
            return false;
        }
        return await _contentFilter.IsGameContentAllowedAsync(prompt, _room.ContentPolicy, _cts.Token);
    }

    /// <summary>
    /// The next prompt nobody has seen this game: <paramref name="preferred"/> when it is ready, else the next planned one,
    /// else a built-in one. If not even one of those is allowed, the game cannot be played.
    /// </summary>
    private async Task<string> NextPromptAsync(Task<IReadOnlyList<string>> planned, Task<string?>? preferred)
    {
        List<string> choices = [];
        if (preferred is { IsCompletedSuccessfully: true } && await preferred is { } written) choices.Add(written);
        if (planned.IsCompletedSuccessfully) choices.AddRange(await planned);
        if (choices.FirstOrDefault(p => !_usedPrompts.Contains(p)) is { } next)
        {
            _usedPrompts.Add(next);
            return next;
        }

        string[] builtIn = TownPrompts.Shuffled(_room.ContentPolicy, _random);
        // More rounds than prompts: repeat one rather than stop the game.
        foreach (string prompt in builtIn.Where(p => !_usedPrompts.Contains(p)).Concat(builtIn))
        {
            if (!await _contentFilter.IsGameContentAllowedAsync(prompt, _room.ContentPolicy, _cts.Token)) continue;
            _usedPrompts.Add(prompt);
            return prompt;
        }

        throw new ContentUnavailableException();
    }

    // ---------------------------------------------------------------- progress

    /// <summary>
    /// How many seats are done with the stage, and which signals that sets off. Call with the gate held. Bots count like
    /// everyone else: a total of only the humans would tell everyone how many bots there are.
    /// </summary>
    private (int Done, int Total)? ComputeProgress()
    {
        PlayerSeat[] required = _kit.RequiredSeats();
        PlayerSeat[] humans = required.Where(s => !s.IsBot).ToArray();
        switch (_room.State.Stage)
        {
            // The flags as well as the stage: between two stages the room still shows the one that is over, and its count must
            // not end the next one.
            case TuringTownStages.Writing when _writing:
            {
                int written = humans.Count(s => _answers.ContainsKey(s.Id));
                if (written > 0 && written * 2 >= humans.Length) _halfWritten.Current.TrySetResult();
                if (written == humans.Length) _allWritten.Current.TrySetResult();
                // A bot that has no card this round counts as done together with the ones that do.
                bool bots = WritingBots(_room.State.Round).All(s => _answers.ContainsKey(s.Id));
                return (written + required.Count(s => s.IsBot && (bots || _answers.ContainsKey(s.Id))), required.Length);
            }
            case TuringTownStages.Lineup when _picking:
            {
                // A bot's pick is only for show, so nobody waits for it: when the last human has locked in, the bots have too.
                bool all = humans.All(s => _lockedMs.ContainsKey(s.Id));
                return (required.Count(s => s.IsBot ? all || _botsPicked.Contains(s.Id) : _lockedMs.ContainsKey(s.Id)), required.Length);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Tells the room how far along the stage is, and ends the stage early once everyone required is done.
    /// A player who has dropped is not waited for.
    /// </summary>
    private async Task UpdateProgressAsync()
    {
        (int Done, int Total)? progress;
        TaskCompletionSource signal;
        long stageSeq;
        lock (_gate)
        {
            stageSeq = _room.StageSeq;
            progress = ComputeProgress();
            // While someone has only just dropped, "everyone is done" does not end the stage: they may yet come back.
            signal = _graces > 0 ? GameClock.NewSignal() : _stageDone.Current;
        }

        if (progress is { } p) await _kit.ReportProgressAsync(stageSeq, p.Done, p.Total, signal);
    }

    /// <summary>
    /// Call when someone connects or drops, so a stage is not held up by a player who left.
    /// </summary>
    /// <remarks>Someone who drops gets <see cref="TuringTownOptions.DropGraceSeconds"/> to come back (a refresh, a locked
    /// screen) before the stage goes on without them.</remarks>
    public Task NotifyPresenceChangedAsync()
    {
        lock (_gate)
        {
            HashSet<Guid> now = ConnectedHumans();
            if (_present.Except(now).Any())
            {
                _graces++;
                _ = EndGraceAsync();
            }
            _present = now;
        }
        return UpdateProgressAsync();
    }

    // Guarded by _gate: the humans who were connected when presence last changed, and how many drops are still being waited out.
    private HashSet<Guid> _present;
    private int _graces;

    private HashSet<Guid> ConnectedHumans() => _room.GetSeats().Where(s => !s.IsBot && s.Connected).Select(s => s.Id).ToHashSet();

    private async Task EndGraceAsync()
    {
        try
        {
            // Never run on inside the caller's lock.
            await Task.Yield();
            await _clock.Delay(TimeSpan.FromSeconds(_opt.DropGraceSeconds), _cts.Token);
            lock (_gate)
                _graces--;
            await UpdateProgressAsync();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The game ended first.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: could not end a dropped player's grace", _room.Code);
        }
    }

    // ---------------------------------------------------------------- calls from the hub (return an error message, or null)

    /// <summary>
    /// Bots that have already been revealed (from Results on). A client that joins late uses this to show them as robots.
    /// </summary>
    public IReadOnlyList<Guid> GetUnmasked()
    {
        lock (_gate)
            return _unmasked.ToArray();
    }

    /// <remarks>
    /// Writing: <see cref="Models.YourTurn.Answers"/> is the player's answer. Lineup and Reveal:
    /// <see cref="Models.YourTurn.Answers"/> is the number of the player's own card (null when they wrote none), and
    /// <see cref="Models.YourTurn.Choices"/> the cards they picked, locked in when <see cref="Models.YourTurn.Submitted"/>; the
    /// Reveal adds how long they took, their points and their place. It goes to that player alone.
    /// </remarks>
    public YourTurn? YourTurn(Guid playerId, long stageSeq)
    {
        lock (_gate)
        {
            switch (_room.State.Stage)
            {
                case TuringTownStages.Writing:
                    return _answers.TryGetValue(playerId, out string? answer)
                        ? new YourTurn(stageSeq, true, Answers: [answer])
                        : new YourTurn(stageSeq, false);
                case TuringTownStages.Lineup or TuringTownStages.Reveal:
                    YourTurn yours = new(stageSeq, _lockedMs.ContainsKey(playerId), Answers: [_cards.FirstOrDefault(c => c.Author == playerId)?.Id])
                    {
                        Choices = _picks.GetValueOrDefault(playerId, []),
                        TookMs = _lockedMs.TryGetValue(playerId, out int took) ? took : null
                    };
                    if (_room.State.Stage != TuringTownStages.Reveal) return yours;
                    int total = _points[playerId];
                    return yours with
                    {
                        Points = _played[^1].Score.Seats.GetValueOrDefault(playerId),
                        Total = total,
                        Place = 1 + _room.GetSeats().Count(s => !s.IsBot && _points[s.Id] > total)
                    };
                default:
                    return null;
            }
        }
    }

    /// <summary>Tells every phone, each on its own, which card is theirs in the stage that just started.</summary>
    private Task TellOwnCardsAsync()
    {
        long stageSeq = _room.StageSeq;
        return Task.WhenAll(_room.GetSeats().Where(s => !s.IsBot && s.Connected)
            .Select(s => YourTurn(s.Id, stageSeq) is { } yours ? _broadcaster.YourTurn(_room, s.Id, yours) : Task.CompletedTask));
    }

    /// <summary>
    /// The host pauses (or resumes) the game. While paused the stage clock stands still, the bots stay quiet and
    /// players cannot write, pick or chat. The state carries <see cref="GameState.PausedAtUtcMs"/> so every screen can show
    /// it, and on resume the deadline moves back by however long the pause lasted.
    /// </summary>
    public Task<string?> SetPausedAsync(bool paused) => _stages.SetPausedAsync(paused);

    public bool IsPaused => _clock.IsPaused;

    public Task<string?> TutorialStepAsync(int step) => _tutorial.StepAsync(step);

    public string? TutorialDone() => _tutorial.Finish();

    public string? EndResults() => _results.Continue();

    /// <summary>The game holds its Results screen until the host or the leader continues.</summary>
    public string? AwaitingContinue => _results.Awaiting;

    string? IAwaitsContinue.Continue() => EndResults();
}
