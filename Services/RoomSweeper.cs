using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;

namespace TuringTown.Services;

/// <summary>
/// Closes rooms nobody is connected to any more: no TV and no player for <see cref="GameOptions.AbandonedRoomMinutes"/>
/// (the TV's tab was closed or lost power, and the phones left). Otherwise such a room, its seats and a running night
/// (with its AI calls) would stay in memory until the server restarts. A room with anyone connected is never touched.
/// </summary>
public sealed class RoomSweeper(RoomManager rooms, RoomCloser closer, TimeProvider time, IOptions<GameOptions> options, ILogger<RoomSweeper> logger)
    : BackgroundService
{
    /// <summary>How often rooms are checked.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly Dictionary<Room, DateTimeOffset> _emptySince = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await SweepAsync(); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not sweep the rooms"); }
            }
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
    }

    /// <summary>One check of every room; returns the rooms it closed.</summary>
    internal async Task<IReadOnlyList<Room>> SweepAsync()
    {
        DateTimeOffset now = time.GetUtcNow();
        TimeSpan limit = TimeSpan.FromMinutes(options.Value.AbandonedRoomMinutes);
        IReadOnlyList<Room> open = rooms.Rooms;
        List<Room> closed = [];

        // Rooms closed some other way are forgotten here too.
        foreach (Room gone in _emptySince.Keys.Except(open).ToArray()) _emptySince.Remove(gone);

        foreach (Room room in open)
        {
            if (room.AnyoneConnected)
            {
                _emptySince.Remove(room);
                continue;
            }

            if (!_emptySince.TryGetValue(room, out DateTimeOffset since))
            {
                _emptySince[room] = now;
                continue;
            }

            if (now - since < limit) continue;
            _emptySince.Remove(room);
            await closer.CloseAsync(room, "abandoned");
            logger.LogInformation("Closed room {Room}: nobody connected for {Minutes} minutes", room.Code, options.Value.AbandonedRoomMinutes);
            closed.Add(room);
        }

        return closed;
    }
}
