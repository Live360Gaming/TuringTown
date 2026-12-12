using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// The how-to-play stage a game can open with: the TV reports each step (the phones follow along) and says when it is
/// over, or the leader skips it. An engine that has a tutorial holds one of these, enters <c>stage</c> itself, and
/// waits for <see cref="Done"/> (or its own time limit); it answers <see cref="IHasTutorial"/> with
/// <see cref="StepAsync"/> and <see cref="Finish"/>.
/// </summary>
internal sealed class TutorialGate(Room room, IRoomBroadcaster broadcaster, string gameKey, string stage)
{
    private readonly TaskCompletionSource _done = GameClock.NewSignal();

    /// <summary>Completes once the tutorial is finished.</summary>
    public Task Done => _done.Task;

    /// <summary>Enters the tutorial stage and waits until it is finished, or for <paramref name="max"/> at most.</summary>
    public async Task RunAsync(GameStages stages, GameClock clock, TimeSpan max)
    {
        await stages.EnterAsync(stage, 0, 0, max, null);
        await clock.WaitAsync(max, Done);
    }

    /// <summary>Shows step <paramref name="step"/> on every screen.</summary>
    public async Task<string?> StepAsync(int step)
    {
        if (step is < 0 or > 100) return "That tutorial step does not exist.";
        if (room.State.GameId != gameKey || !room.TryUpdateState(stage, s => s with { Step = step }, out GameState state))
            return "The tutorial is not running.";

        await broadcaster.StateChanged(room, state);
        return null;
    }

    /// <summary>Ends the tutorial.</summary>
    public string? Finish()
    {
        if (room.State.Stage != stage) return "The tutorial is not running.";
        _done.TrySetResult();
        return null;
    }
}
