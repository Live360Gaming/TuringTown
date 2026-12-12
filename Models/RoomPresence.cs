namespace TuringTown.Models;

/// <summary>
/// Who is connected to a room: the TV's connections, and each human's hub connection and how often they have dropped.
/// Bots have no connection and are always present. Owned by <see cref="Room"/>, which calls it only with its own lock
/// held, so this class has no lock of its own; nothing else may touch it.
/// </summary>
internal sealed class RoomPresence
{
    private sealed class Link
    {
        public string? ConnectionId;
        public int DisconnectCount;
    }

    private readonly Dictionary<Guid, Link> _seats = [];

    /// <summary>The TV's open connections (a refresh opens the new one before the old one reports closing).</summary>
    private readonly HashSet<string> _hostConnections = [];

    /// <summary>True once a TV has joined as the host.</summary>
    public bool HostClaimed { get; private set; }

    /// <summary>True while a TV connection is open.</summary>
    public bool HostConnected => _hostConnections.Count > 0;

    public void ClaimHost(string connectionId)
    {
        HostClaimed = true;
        _hostConnections.Add(connectionId);
    }

    /// <summary>Returns true while another TV connection is still open.</summary>
    public bool ReleaseHost(string connectionId)
    {
        _hostConnections.Remove(connectionId);
        return HostConnected;
    }

    /// <summary>True while the human has a connection.</summary>
    public bool IsConnected(Guid playerId) => ConnectionOf(playerId) is not null;

    /// <summary>The human's current connection, or null while they are away.</summary>
    public string? ConnectionOf(Guid playerId) => _seats.GetValueOrDefault(playerId)?.ConnectionId;

    /// <summary>How many times the human has dropped (see <see cref="Room.TryRemoveDisconnected"/>).</summary>
    public int DisconnectCount(Guid playerId) => _seats.GetValueOrDefault(playerId)?.DisconnectCount ?? 0;

    /// <summary>The human is connected through <paramref name="connectionId"/>. Returns the connection it replaced, or null.</summary>
    public string? Connect(Guid playerId, string connectionId)
    {
        Link link = _seats.TryGetValue(playerId, out Link? found) ? found : _seats[playerId] = new Link();
        string? previous = link.ConnectionId;
        link.ConnectionId = connectionId;
        return previous == connectionId ? null : previous;
    }

    /// <summary>
    /// The human's connection closed. Only their current connection counts (a refresh opens the new connection before
    /// the old one reports closing). Returns true if they are now away.
    /// </summary>
    public bool Disconnect(Guid playerId, string connectionId)
    {
        if (!_seats.TryGetValue(playerId, out Link? link) || link.ConnectionId != connectionId) return false;
        link.ConnectionId = null;
        link.DisconnectCount++;
        return true;
    }

    /// <summary>The seat is gone: forget its connection.</summary>
    public void Forget(Guid playerId) => _seats.Remove(playerId);
}
