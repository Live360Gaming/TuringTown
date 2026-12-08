using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// The screen a game holds at its end (its Results) until the host or the leader continues. An engine that has one
/// holds one of these, enters <c>stage</c> itself, and waits for <see cref="Done"/> (or its own time limit); it
/// answers <see cref="IAwaitsContinue"/> with <see cref="Awaiting"/> and <see cref="Continue"/>.
/// </summary>
internal sealed class ContinueGate(Room room, string stage)
{
    private readonly TaskCompletionSource _done = GameClock.NewSignal();

    /// <summary>Completes once someone continued.</summary>
    public Task Done => _done.Task;

    /// <summary>The stage being held, while it shows.</summary>
    public string? Awaiting => room.State.Stage == stage ? stage : null;

    /// <summary>Moves on from the held screen.</summary>
    public string? Continue()
    {
        if (room.State.Stage != stage) return "The game is not over yet.";
        _done.TrySetResult();
        return null;
    }
}
