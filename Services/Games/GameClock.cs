
namespace TuringTown.Services.Games;

/// <summary>
/// Time for a running game: the current time, waits that end early when a signal arrives, and random pauses.
/// Everything goes through the <see cref="TimeProvider"/> (so tests can drive it) and stops when the game's
/// cancellation token fires. Any game with timed stages can use it.
///
/// The game can be paused (<see cref="Pause"/>). While it is paused, time spent in <see cref="WaitAsync"/> and
/// <see cref="Delay"/> does not count: a wait that had 20 s left when the game was paused still has 20 s left when it
/// resumes.
/// </summary>
internal sealed class GameClock(TimeProvider time, CancellationToken gameToken)
{
    private readonly object _pauseLock = new();
    // Completed when a pause starts (replaced on resume), and completed when the pause ends (replaced on pause).
    private TaskCompletionSource _paused = NewSignal();
    private TaskCompletionSource? _resumed;
    private DateTimeOffset _pausedAt;
    private TimeSpan _pausedFor;

    /// <summary>
    /// The current game time: it stands still while the game is paused. Compare moments kept across a pause (when buzzing
    /// opens) in this time, never in <see cref="UtcNow"/>.
    /// </summary>
    public DateTimeOffset GameNow
    {
        get
        {
            lock (_pauseLock)
                return (_resumed is null ? UtcNow : _pausedAt) - _pausedFor;
        }
    }

    public DateTimeOffset UtcNow => time.GetUtcNow();

    public long ToUnixMs(DateTimeOffset moment) => moment.ToUnixTimeMilliseconds();

    /// <summary>A signal that can be completed once and awaited by anyone, without running continuations inline.</summary>
    public static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When a stage lasting <paramref name="duration"/> from now will end, as Unix milliseconds.</summary>
    public long EndsAt(TimeSpan duration) => ToUnixMs(UtcNow.Add(duration));

    public bool IsPaused
    {
        get
        {
            lock (_pauseLock)
                return _resumed is not null;
        }
    }

    /// <summary>Stops the game's time. Returns false if it was already paused.</summary>
    public bool Pause()
    {
        lock (_pauseLock)
        {
            if (_resumed is not null) return false;
            _resumed = NewSignal();
            _pausedAt = UtcNow;
            _paused.TrySetResult();
            return true;
        }
    }

    /// <summary>Starts the game's time again. Returns false if it was not paused.</summary>
    public bool Resume()
    {
        lock (_pauseLock)
        {
            if (_resumed is not { } resumed) return false;
            _resumed = null;
            _pausedFor += UtcNow - _pausedAt;
            _paused = NewSignal();
            resumed.TrySetResult();
            return true;
        }
    }

    /// <summary>Completes at once while the game runs, or when it resumes. Throws if <paramref name="ct"/> is cancelled.</summary>
    public Task WhenRunning(CancellationToken ct)
    {
        lock (_pauseLock)
            return _resumed?.Task.WaitAsync(ct) ?? Task.CompletedTask;
    }

    /// <summary>A pause in game time (it stretches while the game is paused). Throws when <paramref name="ct"/> is cancelled.</summary>
    public Task Delay(TimeSpan span, CancellationToken ct) => RunningWaitAsync(span, null, ct);

    /// <summary>
    /// Waits for <paramref name="timeout"/> of game time or until <paramref name="signal"/> completes, whichever is
    /// first. A signal that completes while the game is paused takes effect when it resumes.
    /// Throws if the game is cancelled meanwhile.
    /// </summary>
    public Task WaitAsync(TimeSpan timeout, Task? signal = null) => RunningWaitAsync(timeout, signal, gameToken);

    /// <summary>The same wait for a bot's part of a stage: it throws when <paramref name="ct"/> is cancelled.</summary>
    public Task WaitAsync(TimeSpan timeout, Task signal, CancellationToken ct) => RunningWaitAsync(timeout, signal, ct);

    /// <summary>
    /// How long a game holds after its opening for content the AI is still writing, before it starts on built-in content.
    /// </summary>
    public static readonly TimeSpan ContentWait = TimeSpan.FromSeconds(4);

    /// <summary>The same on a night with the real AI, which takes longer and is what the room came for.</summary>
    public static readonly TimeSpan AiContentWait = TimeSpan.FromSeconds(9);

    /// <summary>
    /// Waits for <paramref name="content"/>, up to <see cref="AiContentWait"/> on a night with the real AI and
    /// <see cref="ContentWait"/> otherwise. Returns whether it is ready.
    /// </summary>
    public async Task<bool> ContentReadyAsync(Task content, NightContext? night)
    {
        if (!content.IsCompleted) await WaitAsync(night is { UsesAi: true } ? AiContentWait : ContentWait, content);
        return content.IsCompleted;
    }

    private async Task RunningWaitAsync(TimeSpan span, Task? signal, CancellationToken ct)
    {
        TimeSpan remaining = span;
        while (true)
        {
            Task? resumed;
            Task paused;
            lock (_pauseLock)
            {
                resumed = _resumed?.Task;
                paused = _paused.Task;
            }

            if (resumed is not null)
            {
                await resumed.WaitAsync(ct);
                continue;
            }

            ct.ThrowIfCancellationRequested();
            if (signal is { IsCompleted: true } || remaining <= TimeSpan.Zero) return;

            DateTimeOffset started = GameNow;
            using CancellationTokenSource local = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task delay = Task.Delay(remaining, time, local.Token);

            Task first = signal is null
                ? await Task.WhenAny(delay, paused)
                : await Task.WhenAny(delay, paused, signal);

            local.Cancel();
            ct.ThrowIfCancellationRequested();

            try
            {
                await delay;
            }
            catch (OperationCanceledException)
            {
                // We cancelled it ourselves because the signal arrived or the game was paused.
            }

            // A pause that came before the time was up can be noticed after it on a busy server, so the timer counts only without one.
            if (first == signal || first == delay && !paused.IsCompleted) return;

            // Paused: keep what was left for when the game resumes. In game time, since this may run late, even after the resume.
            remaining -= GameNow - started;
        }
    }

    /// <summary>
    /// Runs a stage that others take part in: <paramref name="start"/> starts their work (the bots') with a token that
    /// is cancelled when the stage ends, then this waits for <paramref name="duration"/> or <paramref name="signal"/>, stops
    /// the work and waits for all of it to finish. Report the stage's progress before calling it, as every game does. Throws
    /// if the game is cancelled meanwhile; the work is stopped then too, and its own failures are observed.
    /// </summary>
    public async Task RunStageAsync(TimeSpan duration, Task? signal, Func<CancellationToken, IEnumerable<Task>> start)
    {
        using CancellationTokenSource stage = CancellationTokenSource.CreateLinkedTokenSource(gameToken);
        Task[] work = start(stage.Token).ToArray();
        try
        {
            await WaitAsync(duration, signal);
        }
        catch
        {
            stage.Cancel();
            _ = Task.WhenAll(work).ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        stage.Cancel();
        await Task.WhenAll(work);
    }

    public static TimeSpan RandomDelay(int minMs, int maxMs, IRandomSource? random = null) =>
        TimeSpan.FromMilliseconds(maxMs <= minMs ? minMs : (random ?? CryptoRandomSource.Instance).Next(minMs, maxMs + 1));

    /// <summary>
    /// How long a bot waits before acting in a stage of <paramref name="stageLength"/>: a random pause from
    /// <paramref name="minMs"/> to <paramref name="maxMs"/>, cut so it still acts <paramref name="marginMs"/> before
    /// the stage ends.
    /// </summary>
    public static TimeSpan BotDelay(int minMs, int maxMs, TimeSpan stageLength, IRandomSource random, int marginMs = 2000)
    {
        int latest = (int)Math.Max(0, Math.Min(maxMs, stageLength.TotalMilliseconds - marginMs));
        return RandomDelay(Math.Min(minMs, latest), latest, random);
    }
}
