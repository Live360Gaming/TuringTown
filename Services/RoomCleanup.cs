using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services;

/// <summary>
/// Undoes what an abandoned request left on the server. A client that gives up on a reply (the player tapped Back, the
/// TV quit) can ignore it, but the room or seat was already made: these free them once their grace time is over.
/// </summary>
internal static class RoomCleanup
{
    /// <summary>Frees a seat taken over HTTP whose phone never connected (see <see cref="GameOptions.JoinConnectGraceSeconds"/>).</summary>
    /// <returns>True if the seat was freed.</returns>
    public static async Task<bool> RemoveUnconnectedSeatAsync(Room room, Guid playerId, TimeSpan grace, TimeProvider time, IRoomBroadcaster broadcaster)
    {
        try
        {
            await Task.Delay(grace, time);
            // A drop count of 0 and not connected: the seat has never been used.
            if (!room.TryRemoveDisconnected(playerId, disconnectCount: 0)) return false;
            await broadcaster.RosterChanged(room);
            return true;
        }
        catch (Exception)
        {
            // Nothing to do: the seat stays until the room closes.
            return false;
        }
    }

    /// <summary>Removes a room no TV ever joined as the host (see <see cref="GameOptions.HostClaimGraceSeconds"/>).</summary>
    /// <param name="remove">Forgets the room (<see cref="RoomManager.Remove(Room)"/>).</param>
    /// <returns>True if the room was removed.</returns>
    public static async Task<bool> RemoveUnclaimedRoomAsync(Room room, TimeSpan grace, TimeProvider time, Func<Room, bool> remove)
    {
        try
        {
            await Task.Delay(grace, time);
            return !room.IsHostClaimed && remove(room);
        }
        catch (Exception)
        {
            // Nothing to do: the room stays until the server restarts.
            return false;
        }
    }
}
