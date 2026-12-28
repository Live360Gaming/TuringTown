namespace TuringTown.Models;

public enum RoomPhase
{
    Lobby,
    InGame
}

public enum RoomJoinError
{
    None,
    RoomFull,
    GameStarted
}

public enum RoomStartError
{
    None,
    NotInLobby,
    NotEnoughPlayers,
    NotAllReady,
    /// <summary>The night could not be set up; the room went back to the lobby.</summary>
    SetupFailed,
    /// <summary>The room was closed (the TV quit, or nobody was left): it never starts another night.</summary>
    Closed
}

public enum ReadyError
{
    None,
    NotInLobby,
    UnknownPlayer
}

public enum CharacterChangeError
{
    None,
    NotInLobby,
    UnknownCharacter
}

/// <summary>
/// A running game.
/// </summary>
/// <param name="games">The games the host can pick, with their player limits. None: the server's limits alone apply.</param>
/// <param name="random">Returns a number in [0, max) for picking characters. Tests pass their own; null is secure random.</param>
public partial class Room(RoomCode rc, GameOptions options, IReadOnlyList<LobbyGame>? games = null, Func<int, int>? random = null)
{
    private readonly IReadOnlyList<LobbyGame> _games = games ?? [];
    private readonly GameOptions _options = options;

    /// <summary>
    /// The code used to join the room.
    /// </summary>
    public RoomCode Code { get; } = rc;

    /// <summary>The goodbye line the last game night here ended on, so the next one picks another.</summary>
    internal string? LastGoodbye { get; set; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _gameMemory = new();

    /// <summary>
    /// What game <paramref name="gameKey"/> keeps about this room from one play to the next (lost with the room), so
    /// Room itself never names a game's things. Never a role, a token or a private answer.
    /// </summary>
    internal T GameMemory<T>(string gameKey) where T : class, new() => (T)_gameMemory.GetOrAdd(gameKey, _ => new T());

    /// <summary>
    /// Secret identifying the host. Required to change settings.
    /// </summary>
    public string HostToken { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// The players currently in the game. Humans join in the lobby, bots are added when the game starts.
    /// </summary>
    private readonly List<Player> _players = new();

    // What the room has published, all guarded by the lock: the state (with its Seq and StageSeq), the bots whose
    // reveal has been published, and the current stage's progress. A join reads them together (Snapshot), so a client
    // never gets a state from one moment and an unmasked list from another.
    private GameState _state = GameState.InLobby(GameIds.Night) with { Seq = 1, StageSeq = 1 };
    private readonly HashSet<Guid> _unmasked = [];
    private ProgressInfo? _progress;
    private bool _closed;

    /// <summary>Who is connected: the TV, and each human's connection and drop count.</summary>
    private readonly RoomPresence _presence = new();

    // Guards every field above (and the presence). Private, so no other code can take it (lock (room) elsewhere would share it).
    private readonly object _gate = new();

    // Must be called with the lock held.
    private Player? Find(Guid id) => _players.FirstOrDefault(p => p.Id == id);

    // Must be called with the lock held.
    private Player? FindHuman(Guid id) => _players.FirstOrDefault(p => p.Id == id && !p.IsBot);

    // Compares in constant time, so the time taken does not tell how much of a guessed token was right.
    private static bool TokenEquals(string? given, string expected) =>
        given is not null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(expected));

    // New sessions default to the most players every game allows.
    private RoomSettings _settings = new(LimitsFor(options, games ?? [], []).Max, FamilyFriendly: true);

    /// <summary>
    /// The current stage of the game.
    /// </summary>
    public GameState State
    {
        get
        {
            lock (_gate)
                return _state;
        }
    }

    public bool IsHost(string? token) => TokenEquals(token, HostToken);

    /// <summary>
    /// Adds a new player if the room is in the lobby and below its player limit.
    /// </summary>
    /// <param name="realName">The name they gave, or null (see <see cref="Player.RealName"/>).</param>
    public bool TryAddPlayer(out Player? player, out RoomJoinError error, string? realName = null)
    {
        // The check and the add share one lock so the limit can never be exceeded by concurrent joins.
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby)
            {
                player = null;
                error = RoomJoinError.GameStarted;
                return false;
            }

            if (_players.Count >= _settings.MaxPlayers)
            {
                player = null;
                error = RoomJoinError.RoomFull;
                return false;
            }

            player = NewPlayer(isBot: false, realName);
            _players.Add(player);
            error = RoomJoinError.None;
            return true;
        }
    }

    // Must be called with the lock held.
    private Player NewPlayer(bool isBot, string? realName = null)
    {
        var (alias, color) = Aliases.PickRandom(_players.Select(p => p.Alias));
        return new Player
        {
            Id = Guid.NewGuid(),
            Token = isBot ? string.Empty : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)),
            CharacterId = Characters.PickRandom(random),
            Alias = alias,
            RealName = realName,
            Color = color,
            IsBot = isBot,
            // Bots only join when the night starts, when every human is ready: they are seated ready too, so the flag
            // is the same for every seat in a game.
            Ready = isBot
        };
    }

    /// <summary>
    /// Looks up a player by id, verifying their secret token.
    /// </summary>
    public bool TryGetPlayer(Guid id, string? token, out Player? player)
    {
        lock (_gate)
        {
            player = FindHuman(id);
            if (player is null || !TokenEquals(token, player.Token))
            {
                player = null;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Lets a player in the lobby switch to any character (faces may repeat, see <see cref="Characters"/>).
    /// </summary>
    public CharacterChangeError TryChangeCharacter(Guid playerId, string characterId)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby) return CharacterChangeError.NotInLobby;
            if (!Characters.All.Contains(characterId)) return CharacterChangeError.UnknownCharacter;

            Player? player = FindHuman(playerId);
            if (player is null) return CharacterChangeError.UnknownCharacter;
            player.CharacterId = characterId;
            return CharacterChangeError.None;
        }
    }

    /// <summary>
    /// Sets a player's lobby ready flag.
    /// </summary>
    public ReadyError TrySetReady(Guid playerId, bool ready)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby) return ReadyError.NotInLobby;

            Player? player = FindHuman(playerId);
            if (player is null) return ReadyError.UnknownPlayer;

            player.Ready = ready;
            return ReadyError.None;
        }
    }

    /// <summary>
    /// True if this player is the leader: the first human to have joined, who may start the game.
    /// </summary>
    public bool IsLeader(Guid playerId)
    {
        lock (_gate)
            return _players.FirstOrDefault(p => !p.IsBot)?.Id == playerId;
    }

    /// <summary>
    /// Marks the room closed, for good: a connection that still holds it (the hub keeps the room per connection) can no
    /// longer start a night in it. See <see cref="Services.RoomCloser"/>.
    /// </summary>
    public void Close()
    {
        lock (_gate) _closed = true;
    }

    public bool IsClosed
    {
        get
        {
            lock (_gate) return _closed;
        }
    }

    /// <summary>
    /// Moves the room out of the lobby once enough humans have joined and all are ready, and seats the bots. The same
    /// seats play every game of the night.
    /// </summary>
    /// <param name="botCountFor">How many bots to add for the given number of humans.</param>
    public RoomStartError TryStart(Func<int, int> botCountFor)
    {
        lock (_gate)
        {
            if (_closed) return RoomStartError.Closed;
            if (_state.Stage != NightStages.Lobby) return RoomStartError.NotInLobby;

            int humans = _players.Count;
            if (humans < LimitsFor(_options, _games, _settings.Games).Min) return RoomStartError.NotEnoughPlayers;
            if (_players.Any(p => !p.Ready)) return RoomStartError.NotAllReady;

            int bots = botCountFor(humans);
            for (int i = 0; i < bots; i++)
                _players.Add(NewPlayer(isBot: true));

            Publish(new GameState(GameIds.Night, NightStages.Planning, 0, 0, null, null), newStage: true);
            return RoomStartError.None;
        }
    }

    /// <summary>
    /// Enters a new stage and returns the state as published (with its <see cref="GameState.Seq"/> and
    /// <see cref="GameState.StageSeq"/>). <paramref name="unmask"/> are the bots this state reveals: they become public
    /// in the same step as the state that announces them, never before it.
    /// </summary>
    internal GameState SetState(GameState state, IEnumerable<Guid>? unmask = null)
    {
        lock (_gate)
        {
            if (unmask is not null) _unmasked.UnionWith(unmask);
            return Publish(state, newStage: true);
        }
    }

    // Must be called with the lock held.
    private GameState Publish(GameState state, bool newStage)
    {
        long stageSeq = newStage ? _state.StageSeq + 1 : _state.StageSeq;
        if (newStage) _progress = null;
        _state = state with { Seq = _state.Seq + 1, StageSeq = stageSeq, Unmasked = _unmasked.Count > 0 ? _unmasked.ToArray() : null };
        return _state;
    }

    /// <summary>
    /// Changes the state only if the room is still in <paramref name="expected"/>, so a late call can never
    /// overwrite a stage the game has already moved on from.
    /// </summary>
    internal bool TryUpdateState(string expected, Func<GameState, GameState> change, out GameState state)
    {
        lock (_gate)
        {
            if (_state.Stage != expected)
            {
                state = _state;
                return false;
            }

            state = Publish(change(_state), newStage: false);
            return true;
        }
    }

    /// <summary>
    /// Everyone in the room as clients may see them. In a game: sorted by alias, so seat order never gives a bot away.
    /// In the lobby: anonymous seats (<see cref="PlayerSeat.ToLobbyInfo"/>) sorted by their random lobby key, so nothing
    /// seen in the lobby can be matched to a player once the bots have joined.
    /// </summary>
    public IReadOnlyList<PlayerInfo> GetRoster()
    {
        lock (_gate)
        {
            return _state.Stage == NightStages.Lobby
                ? _players.Select(ToSeat).OrderBy(s => s.LobbyKey).Select(s => s.ToLobbyInfo()).ToArray()
                // The leader is always a human, so in a game no seat in the shared roster carries it: each player learns
                // their own flag from their own view (GetPlayerInfo).
                : _players.OrderBy(p => p.Alias, StringComparer.Ordinal).Select(ToSeat).Select(s => s.ToInfo() with { Leader = false }).ToArray();
        }
    }

    /// <summary>One player's own full view (name, face, color), for that player only. Null for an unknown id.</summary>
    public PlayerInfo? GetPlayerInfo(Guid playerId)
    {
        lock (_gate)
            return Find(playerId) is { } player ? ToSeat(player).ToInfo() : null;
    }

    /// <summary>The player's seat in the lobby's anonymous roster, or null for an unknown id.</summary>
    public Guid? GetLobbyKey(Guid playerId)
    {
        lock (_gate)
            return Find(playerId)?.LobbyKey;
    }

    /// <summary>
    /// What the room has published, read in one step: the state, the roster, the bots revealed so far and the current
    /// stage's progress. A joining client gets exactly this, so all of it agrees.
    /// </summary>
    public RoomPublication Snapshot()
    {
        lock (_gate)
        {
            ProgressInfo? progress = _progress is { } p && p.StageSeq == _state.StageSeq ? p : null;
            return new RoomPublication(_state, GetRoster(), _unmasked.ToArray(), progress);
        }
    }

    /// <summary>The bots whose reveal has been published (by the state that announced it).</summary>
    public IReadOnlyList<Guid> Unmasked
    {
        get
        {
            lock (_gate)
                return _unmasked.ToArray();
        }
    }

    /// <summary>
    /// Records the progress of the stage <see cref="ProgressInfo.StageSeq"/>, unless the room has already moved on.
    /// Returns false for a stale count.
    /// </summary>
    internal bool RecordProgress(ProgressInfo progress)
    {
        lock (_gate)
        {
            if (progress.StageSeq != _state.StageSeq) return false;
            _progress = progress;
            return true;
        }
    }

    /// <summary>The current <see cref="GameState.StageSeq"/>.</summary>
    internal long StageSeq
    {
        get
        {
            lock (_gate)
                return _state.StageSeq;
        }
    }

    /// <summary>
    /// A server-side copy of every seat, including the secret role.
    /// </summary>
    internal IReadOnlyList<PlayerSeat> GetSeats()
    {
        lock (_gate)
            return _players.OrderBy(p => p.Alias, StringComparer.Ordinal).Select(ToSeat).ToArray();
    }

    /// <summary>
    /// The names players gave when they joined, for the Finale only (<see cref="FinaleData.Names"/>): bots have none, so a
    /// name seen any earlier would mark its player as human.
    /// </summary>
    internal IReadOnlyList<RealName> RealNames()
    {
        lock (_gate)
            return _players.Where(p => p.RealName is not null).OrderBy(p => p.Alias, StringComparer.Ordinal)
                .Select(p => new RealName(p.Id, p.RealName!)).ToArray();
    }

    internal bool TryGetSeat(Guid id, out PlayerSeat seat)
    {
        lock (_gate)
        {
            Player? player = Find(id);
            seat = player is null ? default : ToSeat(player);
            return player is not null;
        }
    }

    // Must be called with the lock held (the leader is the first human in join order).
    private PlayerSeat ToSeat(Player p) => new(p.Id, p.Alias, p.Color, p.CharacterId, p.IsBot, p.Alive, p.IsBot || _presence.IsConnected(p.Id),
        p.Ready, !p.IsBot && _players.FirstOrDefault(x => !x.IsBot) == p, p.LobbyKey) { IsSaboteur = p.IsSaboteur };

    /// <summary>
    /// Makes this human tonight's Saboteur (secretly on the AI side) until the room is back in the lobby. Refused for a
    /// bot or an unknown seat, in the lobby, or when the night already has one.
    /// </summary>
    internal bool AssignSaboteur(Guid playerId)
    {
        lock (_gate)
        {
            if (_state.Stage == NightStages.Lobby || _players.Any(p => p.IsSaboteur)) return false;
            if (Find(playerId) is not { IsBot: false } player) return false;
            player.IsSaboteur = true;
            return true;
        }
    }

    /// <summary>
    /// Marks the player as connected through the given hub connection. A newer connection takes the seat over: the
    /// older one, returned so the caller can let it go, may no longer act for the seat (see <see cref="IsCurrentConnection"/>).
    /// </summary>
    /// <returns>The connection this one replaced, or null.</returns>
    public string? SetConnected(Guid playerId, string connectionId)
    {
        lock (_gate)
        {
            return Find(playerId) is null ? null : _presence.Connect(playerId, connectionId);
        }
    }

    /// <summary>True while <paramref name="connectionId"/> is the connection that owns the player's seat.</summary>
    public bool IsCurrentConnection(Guid playerId, string connectionId)
    {
        lock (_gate)
            return Find(playerId) is not null && _presence.ConnectionOf(playerId) == connectionId;
    }

    /// <summary>A TV joined as the host on <paramref name="connectionId"/>. A room nobody ever hosts is removed (see <see cref="IsHostClaimed"/>).</summary>
    public void ClaimHost(string connectionId)
    {
        lock (_gate)
            _presence.ClaimHost(connectionId);
    }

    /// <summary>A TV's connection closed. Returns true while another TV connection is still open.</summary>
    public bool ReleaseHost(string connectionId)
    {
        lock (_gate)
            return _presence.ReleaseHost(connectionId);
    }

    /// <summary>True while a TV or any human is connected: a room nobody is connected to for long is closed (RoomSweeper).</summary>
    public bool AnyoneConnected
    {
        get
        {
            lock (_gate)
                return _presence.HostConnected || _players.Any(p => !p.IsBot && _presence.IsConnected(p.Id));
        }
    }

    public bool IsHostClaimed
    {
        get
        {
            lock (_gate)
                return _presence.HostClaimed;
        }
    }

    /// <summary>
    /// Marks the player as disconnected, but only if <paramref name="connectionId"/> is still their current
    /// connection (a refresh opens the new connection before the old one reports closing).
    /// </summary>
    /// <returns>True if the roster changed.</returns>
    public bool SetDisconnected(Guid playerId, string connectionId)
    {
        lock (_gate)
        {
            Player? player = Find(playerId);
            return player is { IsBot: false } && _presence.Disconnect(playerId, connectionId);
        }
    }

    /// <summary>
    /// How long a player who drops out of the lobby keeps their seat.
    /// </summary>
    public TimeSpan LobbyDisconnectGrace => TimeSpan.FromSeconds(_options.LobbyDisconnectGraceSeconds);

    /// <summary>
    /// The player's current drop count (see <see cref="RoomPresence.DisconnectCount"/>): a pending "clear them from the
    /// lobby" timer only acts if it has not changed since it started.
    /// </summary>
    public int GetDisconnectCount(Guid playerId)
    {
        lock (_gate)
            return Find(playerId) is null ? 0 : _presence.DisconnectCount(playerId);
    }

    /// <summary>The humans who are not connected, with their drop counts (see <see cref="TryRemoveDisconnected"/>).</summary>
    public IReadOnlyList<(Guid PlayerId, int DisconnectCount)> AwaySeats()
    {
        lock (_gate)
            return _players.Where(p => !p.IsBot && !_presence.IsConnected(p.Id)).Select(p => (p.Id, _presence.DisconnectCount(p.Id))).ToArray();
    }

    /// <summary>
    /// Frees the seat of a human who dropped out in the lobby and has not come back since
    /// (<paramref name="disconnectCount"/> is the drop the timer was started for). With a count of 0 it frees a seat that
    /// was taken over HTTP but never connected (an abandoned join).
    /// </summary>
    /// <returns>True if the player was removed.</returns>
    public bool TryRemoveDisconnected(Guid playerId, int disconnectCount)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby) return false;

            Player? player = FindHuman(playerId);
            if (player is null || _presence.IsConnected(playerId) || _presence.DisconnectCount(playerId) != disconnectCount) return false;

            _players.Remove(player);
            _presence.Forget(playerId);
            return true;
        }
    }

    /// <summary>The player's current connection, or null while they are away (and always null for a bot).</summary>
    internal string? ConnectionOf(Guid playerId)
    {
        lock (_gate)
            return Find(playerId) is null ? null : _presence.ConnectionOf(playerId);
    }

    /// <summary>
    /// A human leaves the lobby on purpose (the Leave button): the seat is freed at once, with no grace period. If
    /// they were the leader, the next human to have joined becomes the leader.
    /// </summary>
    /// <returns>True if the player was removed.</returns>
    public bool TryRemovePlayer(Guid playerId)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby) return false;
            if (_players.RemoveAll(p => p.Id == playerId && !p.IsBot) == 0) return false;
            _presence.Forget(playerId);
            return true;
        }
    }

    /// <summary>
    /// Votes a player out. They stay in the room as a spectator.
    /// </summary>
    internal void Eliminate(Guid playerId)
    {
        lock (_gate)
        {
            Player? player = Find(playerId);
            if (player is not null) player.Alive = false;
        }
    }

    /// <summary>
    /// Brings every seat back into play, so a player voted out in one game plays the next.
    /// </summary>
    internal void ReviveAll()
    {
        lock (_gate)
        {
            foreach (Player player in _players)
                player.Alive = true;
        }
    }

    /// <summary>
    /// Ends the game night: bots leave, everyone is alive again and the room is back in the lobby.
    /// </summary>
    internal void ResetToLobby()
    {
        lock (_gate)
        {
            _players.RemoveAll(p => p.IsBot);
            foreach (Player player in _players)
            {
                player.Alive = true;
                player.Ready = false;
                player.IsSaboteur = false;
            }
            _unmasked.Clear();
            Publish(GameState.InLobby(GameIds.Night), newStage: true);
        }
    }
}
