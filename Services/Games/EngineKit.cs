using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// The plumbing every game engine needs, composed in rather than inherited (an engine holds one and keeps its own lock
/// and rules): the engine's lifetime (cancel and dispose), the check that a hub call comes from a human seat, the
/// progress of a stage that waits for everyone, and the standings by points.
/// </summary>
internal sealed class EngineKit(Room room, IRoomBroadcaster broadcaster) : IDisposable
{
    /// <summary>What a hub call from a seat that is not a human player in this room is told.</summary>
    public const string UnknownPlayer = "Unknown player.";

    /// <summary>Cancelled when the game is cancelled or disposed. Everything the engine starts runs on its token.</summary>
    public CancellationTokenSource Lifetime { get; } = new();

    /// <summary>Stops the game early (the room was closed). Safe to call after the engine was disposed.</summary>
    public void Cancel()
    {
        try
        {
            Lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    public void Dispose()
    {
        Lifetime.Cancel();
        Lifetime.Dispose();
    }

    /// <summary>
    /// Work started before anyone waits for it (<see cref="IPreparesContent"/>): if the game never starts, its failure is
    /// observed here. Whoever does wait for it still gets the exception.
    /// </summary>
    public static Task<T> Observed<T>(Task<T> work)
    {
        _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return work;
    }

    /// <summary>The seat of a human player. Bots never call the hub: they act through the engine's own methods.</summary>
    public bool TryGetHuman(Guid playerId, out PlayerSeat seat) => room.TryGetSeat(playerId, out seat) && !seat.IsBot;

    /// <summary>
    /// The seats a stage waits for: every bot, and every human who is connected (a stage must not wait for a player
    /// who left). Safe to call under the engine's lock (the room's lock comes after it).
    /// </summary>
    public PlayerSeat[] RequiredSeats() => room.GetSeats().Where(s => s.IsBot || s.Connected).ToArray();

    /// <summary>
    /// Sends the stage's progress (<paramref name="stageSeq"/> names the stage entry it is for), and ends the stage by
    /// completing <paramref name="stageDone"/> once everyone required is done. Never call it with a lock held.
    /// </summary>
    public async Task ReportProgressAsync(long stageSeq, int done, int total, TaskCompletionSource stageDone)
    {
        var progress = new ProgressInfo(stageSeq, done, total);
        // The room keeps the latest count for joining clients and drops one for a stage that is already over.
        if (room.RecordProgress(progress)) await broadcaster.Progress(room, progress);
        if (done >= total) stageDone.TrySetResult();
    }

    /// <summary>Every seat with its points, most first; equal points by alias, so the order never depends on seating.</summary>
    public static IReadOnlyList<Standing> Standings(IEnumerable<PlayerSeat> seats, IReadOnlyDictionary<Guid, int> points) =>
        seats.Select(s => new Standing(s.Id, s.Alias, points.GetValueOrDefault(s.Id)))
            .OrderByDescending(s => s.Points).ThenBy(s => s.Alias, StringComparer.Ordinal).ToArray();
}
