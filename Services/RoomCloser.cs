using Microsoft.AspNetCore.SignalR;
using TuringTown.Hubs;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services;

/// <summary>
/// Closes a room: everyone still connected is told why (<c>RoomClosed</c>), its game stops and its code stops working.
/// The TV quitting (the hub's <c>CloseRoom</c>) and the sweep of abandoned rooms (<see cref="RoomSweeper"/>) both end here.
/// </summary>
public sealed class RoomCloser(IHubContext<GameHub> hub, RoomManager rooms, GameCoordinator games)
{
    /// <param name="reason">Sent to the clients: <c>host</c> (the TV quit) or <c>abandoned</c> (the sweep).</param>
    /// <param name="exceptConnectionId">The connection that asked, which is not told.</param>
    public async Task CloseAsync(Room room, string reason, string? exceptConnectionId = null)
    {
        string group = room.Code.ToString();
        IClientProxy clients = exceptConnectionId is null ? hub.Clients.Group(group) : hub.Clients.GroupExcept(group, exceptConnectionId);
        // The code stops working first, so a client that reacts to the message by joining again is refused, and the room
        // is closed before its night is stopped, so a start racing this either is refused or finds the room closed.
        room.Close();
        rooms.Remove(room);
        games.StopGame(room);
        await clients.SendAsync("RoomClosed", reason);
    }
}
