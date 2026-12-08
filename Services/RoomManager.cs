using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services;

/// <summary>
/// Manages the currently running rooms. Each room offers the enabled games, so its player limits follow the ones the
/// host picks.
/// </summary>
public class RoomManager(IOptions<GameOptions> options, GameCatalog games)
{
    private readonly ConcurrentDictionary<RoomCode, Room> _rooms = new();
    private readonly IReadOnlyList<LobbyGame> _lobbyGames = games.LobbyGames();

    /// <summary>
    /// Creates a new room with the given code, or returns the existing one.
    /// </summary>
    /// <param name="roomCode"></param>
    /// <returns></returns>
    public Room GetOrCreateRoom(RoomCode roomCode) => _rooms.GetOrAdd(roomCode, rc => new Room(rc, options.Value, _lobbyGames));

    /// <summary>
    /// Looks up an existing room without creating it.
    /// </summary>
    public bool TryGetRoom(RoomCode roomCode, out Room? room) => _rooms.TryGetValue(roomCode, out room);

    /// <summary>
    /// Forgets a room (the host closed it), so its code can no longer be joined.
    /// </summary>
    public bool Remove(RoomCode roomCode) => _rooms.TryRemove(roomCode, out _);

    /// <summary>Forgets <paramref name="room"/> only if its code still belongs to that same room.</summary>
    public bool Remove(Room room) => _rooms.TryRemove(new KeyValuePair<RoomCode, Room>(room.Code, room));
}
