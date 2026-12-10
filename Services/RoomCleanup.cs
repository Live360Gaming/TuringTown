using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services;

/// <summary>
/// Undoes what an abandoned request left on the server. A client that gives up on a reply (the player tapped Back, the
/// TV quit) can ignore it, but the room or seat was already made: these free them once their grace time is over.
/// </summary>
internal static class RoomCleanup
{
    /// <summary>
    /// Frees a seat in the lobby once <paramref name="grace"/> is over, unless its player came back meanwhile:
    /// <paramref name="disconnectCount"/> is the drop the timer was started for (0 for a seat taken over HTTP whose phone
    /// never connected, see <see cref="GameOptions.JoinConnectGraceSeconds"/>). The TV owns the room, so it stays open;
    /// if the leader left, the next player to have joined leads now.
    /// </summary>
    /// <returns>True if the seat was freed.</returns>
    public static async Task<bool> RemoveSeatAfterGraceAsync(Room room, Guid playerId, int disconnectCount, TimeSpan grace, TimeProvider time,
        IRoomBroadcaster broadcaster, ILogger? logger = null)
    {
        try
        {
            await Task.Delay(grace, time);
            if (!room.TryRemoveDisconnected(playerId, disconnectCount)) return false;
            await broadcaster.RosterChanged(room);
            return true;
        }
        catch (Exception ex)
        {
            // The seat stays, and is cleared the next time the player drops or the room closes.
            logger?.LogWarning(ex, "Room {Room}: could not free an abandoned seat", room.Code);
            return false;
        }
    }

    /// <summary>
    /// A night just ended: every human who is away (a dead phone, or a player who quit mid-game) gets the lobby's grace
    /// to come back, as if they had dropped in the lobby. Otherwise their seat, never ready, would block the next Start.
    /// </summary>
    public static void ClearAwaySeatsAfterNight(Room room, TimeProvider time, IRoomBroadcaster broadcaster, ILogger? logger = null)
    {
        foreach ((Guid playerId, int disconnectCount) in room.AwaySeats())
            _ = RemoveSeatAfterGraceAsync(room, playerId, disconnectCount, room.LobbyDisconnectGrace, time, broadcaster, logger);
    }

    /// <summary>Removes a room no TV ever joined as the host (see <see cref="GameOptions.HostClaimGraceSeconds"/>).</summary>
    /// <param name="remove">Forgets the room (<see cref="RoomManager.Remove(Room)"/>).</param>
    /// <returns>True if the room was removed.</returns>
    public static async Task<bool> RemoveUnclaimedRoomAsync(Room room, TimeSpan grace, TimeProvider time, Func<Room, bool> remove, ILogger? logger = null)
    {
        try
        {
            await Task.Delay(grace, time);
            return !room.IsHostClaimed && remove(room);
        }
        catch (Exception ex)
        {
            // The room stays until the sweep of abandoned rooms closes it.
            logger?.LogWarning(ex, "Room {Room}: could not remove a room no TV claimed", room.Code);
            return false;
        }
    }
}
