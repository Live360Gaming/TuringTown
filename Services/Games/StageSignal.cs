namespace TuringTown.Services.Games;

/// <summary>
/// The signal that ends a timed stage early: a fresh one at each stage entry (<see cref="Reset"/>), completed once
/// everyone required is done (see <see cref="EngineKit.ReportProgressAsync"/>). The stage waits on <see cref="Task"/>
/// through <see cref="GameClock.WaitAsync"/> or <see cref="GameClock.RunStageAsync"/>.
///
/// It has its own lock and takes no other, so it is safe to use from any thread and with the engine's lock held. Only
/// the stage loop resets it, so the stage may read <see cref="Task"/> after its reset without the engine's lock (as
/// <see cref="GameClock.RunStageAsync"/> callers do): a signal completed in between is still this stage's. A player's
/// action reads <see cref="Current"/> under the engine's lock together with the state it checked (so it cannot complete
/// the next stage's signal), and completes it after releasing that lock.
/// </summary>
internal sealed class StageSignal
{
    private readonly object _lock = new();
    private TaskCompletionSource _current = GameClock.NewSignal();

    /// <summary>The signal of the stage running now.</summary>
    public TaskCompletionSource Current
    {
        get
        {
            lock (_lock)
                return _current;
        }
    }

    /// <summary>What the stage running now waits on.</summary>
    public Task Task => Current.Task;

    /// <summary>Starts a new signal for the next stage (or the next part of one), and returns the one it replaces.</summary>
    public TaskCompletionSource Reset()
    {
        lock (_lock)
        {
            TaskCompletionSource old = _current;
            _current = GameClock.NewSignal();
            return old;
        }
    }
}
