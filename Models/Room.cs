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
    SetupFailed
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

public enum RoomSettingsError
{
    None,
    NotInLobby,
    BelowMinimum,
    AboveServerMaximum,
    BelowPlayerCount,

    /// <summary>A picked game is not one the room offers, or is picked twice.</summary>
    UnknownGame,

    /// <summary>The picked games' player limits do not overlap (one needs more players than another allows).</summary>
    GamesDoNotFit,

    /// <summary>More players have joined than a picked game allows.</summary>
    TooManyPlayersForGames
}

/// <summary>
/// Session-level settings chosen by the host.
/// </summary>
public readonly record struct RoomSettings(int MaxPlayers, bool FamilyFriendly)
{
    /// <summary>
    /// The games the host picked, in the order they are played. Empty: the AI picks the order of every game (the
    /// default). One game: just that game, without the night's Planning or Scoreboard.
    /// </summary>
    public IReadOnlyList<string> Games { get; init; } = [];

    /// <summary>When the host picked a single game: whether the night's Finale (every role, Humans vs AI) follows it.</summary>
    public bool FinalReveal { get; init; } = true;

    /// <summary>Whether a human may secretly play for the AI side tonight (see <see cref="SaboteurMode"/>).</summary>
    public SaboteurMode Saboteur { get; init; } = SaboteurMode.Off;
}

/// <summary>
/// Whether a game night has a Saboteur: one human, picked at random by the server, secretly playing for the AI side.
/// </summary>
public enum SaboteurMode
{
    /// <summary>No Saboteur (the default).</summary>
    Off,

    /// <summary>A Saboteur whenever enough humans play.</summary>
    On,

    /// <summary>The AI team decides whether there is one tonight. Every screen looks the same as with <see cref="On"/>.</summary>
    AiDecides
}

/// <summary>A game the host can pick in the lobby, and how many humans it can be played with (its game.json).</summary>
public readonly record struct LobbyGame(string Id, string Title, int MinPlayers, int MaxPlayers);

/// <summary>
/// A consistent view of a room, safe to serialize. <paramref name="ServerMaxPlayers"/> and
/// <paramref name="MinPlayers"/> are the limits for the games picked (see <see cref="RoomSettings.Games"/>), within
/// the server's own; <paramref name="AvailableGames"/> are the games the host can pick.
/// </summary>
public readonly record struct RoomSnapshot(
    RoomPhase Phase,
    int PlayerCount,
    RoomSettings Settings,
    int ServerMaxPlayers,
    int MinPlayers,
    IReadOnlyList<LobbyGame> AvailableGames);

/// <summary>
/// A running game.
/// </summary>
/// <param name="games">The games the host can pick, with their player limits. None: the server's limits alone apply.</param>
/// <param name="random">Returns a number in [0, max) for picking characters. Tests pass their own; null is secure random.</param>
public class Room(RoomCode rc, GameOptions options, IReadOnlyList<LobbyGame>? games = null, Func<int, int>? random = null)
{
    private readonly IReadOnlyList<LobbyGame> _games = games ?? [];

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

    /// <summary>True once a TV has joined as the host (see <see cref="ClaimHost"/>).</summary>
    private bool _hostClaimed;

    /// <summary>The TV's open connections (a refresh opens the new one before the old one reports closing).</summary>
    private readonly HashSet<string> _hostConnections = [];

    // Guards every field above. Private, so no other code can take it (lock (room) elsewhere would share it).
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
    /// The content policy other systems should apply to anything generated for this room.
    /// </summary>
    public ContentPolicy ContentPolicy
    {
        get
        {
            lock (_gate)
                return new ContentPolicy(_settings.FamilyFriendly);
        }
    }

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

    public RoomSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            (int min, int max) = LimitsFor(options, _games, _settings.Games);
            return new RoomSnapshot(PhaseOf(_state), _players.Count, _settings, max, min, _games);
        }
    }

    /// <summary>
    /// How many humans the room can be played with: the server's limits, narrowed to what every picked game allows
    /// (every game the room offers when none is picked, since the AI may choose any of them). Min may exceed Max when
    /// the games do not fit together.
    /// </summary>
    private static (int Min, int Max) LimitsFor(GameOptions options, IReadOnlyList<LobbyGame> games, IReadOnlyList<string> picked)
    {
        int min = options.MinPlayers, max = options.MaxPlayers;
        foreach (LobbyGame game in games.Where(g => picked.Count == 0 || picked.Contains(g.Id)))
        {
            min = Math.Max(min, game.MinPlayers);
            max = Math.Min(max, game.MaxPlayers);
        }
        return (min, max);
    }

    private static RoomPhase PhaseOf(GameState state) => state.Stage == NightStages.Lobby ? RoomPhase.Lobby : RoomPhase.InGame;

    /// <summary>
    /// Adds a new player if the room is in the lobby and below its player limit.
    /// </summary>
    public bool TryAddPlayer(out Player? player, out RoomJoinError error)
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

            player = NewPlayer(isBot: false);
            _players.Add(player);
            error = RoomJoinError.None;
            return true;
        }
    }

    // Must be called with the lock held.
    private Player NewPlayer(bool isBot)
    {
        var (alias, color) = Aliases.PickRandom(_players.Select(p => p.Alias));
        return new Player
        {
            Id = Guid.NewGuid(),
            Token = isBot ? string.Empty : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)),
            CharacterId = Characters.PickRandom(random),
            Alias = alias,
            Color = color,
            IsBot = isBot,
            // Bots are always "online"; there is no connection to lose.
            Connected = isBot,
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
    /// Moves the room out of the lobby once enough humans have joined and all are ready, and seats the bots. The same
    /// seats play every game of the night.
    /// </summary>
    /// <param name="botCountFor">How many bots to add for the given number of humans.</param>
    public RoomStartError TryStart(Func<int, int> botCountFor)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby) return RoomStartError.NotInLobby;

            int humans = _players.Count;
            if (humans < LimitsFor(options, _games, _settings.Games).Min) return RoomStartError.NotEnoughPlayers;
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
    private PlayerSeat ToSeat(Player p) => new(p.Id, p.Alias, p.Color, p.CharacterId, p.IsBot, p.Alive, p.Connected,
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
            Player? player = Find(playerId);
            if (player is null) return null;
            string? previous = player.ConnectionId;
            player.ConnectionId = connectionId;
            player.Connected = true;
            return previous == connectionId ? null : previous;
        }
    }

    /// <summary>True while <paramref name="connectionId"/> is the connection that owns the player's seat.</summary>
    public bool IsCurrentConnection(Guid playerId, string connectionId)
    {
        lock (_gate)
            return Find(playerId)?.ConnectionId == connectionId;
    }

    /// <summary>A TV joined as the host on <paramref name="connectionId"/>. A room nobody ever hosts is removed (see <see cref="IsHostClaimed"/>).</summary>
    public void ClaimHost(string connectionId)
    {
        lock (_gate)
        {
            _hostClaimed = true;
            _hostConnections.Add(connectionId);
        }
    }

    /// <summary>A TV's connection closed. Returns true while another TV connection is still open.</summary>
    public bool ReleaseHost(string connectionId)
    {
        lock (_gate)
        {
            _hostConnections.Remove(connectionId);
            return _hostConnections.Count > 0;
        }
    }

    /// <summary>True while a TV or any human is connected: a room nobody is connected to for long is closed (RoomSweeper).</summary>
    public bool AnyoneConnected
    {
        get
        {
            lock (_gate)
                return _hostConnections.Count > 0 || _players.Any(p => !p.IsBot && p.Connected);
        }
    }

    public bool IsHostClaimed
    {
        get
        {
            lock (_gate)
                return _hostClaimed;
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
            if (player is null || player.IsBot || player.ConnectionId != connectionId) return false;
            player.ConnectionId = null;
            player.Connected = false;
            player.DisconnectCount++;
            return true;
        }
    }

    /// <summary>
    /// How long a player who drops out of the lobby keeps their seat.
    /// </summary>
    public TimeSpan LobbyDisconnectGrace => TimeSpan.FromSeconds(options.LobbyDisconnectGraceSeconds);

    /// <summary>
    /// The player's current drop count (see <see cref="Player.DisconnectCount"/>).
    /// </summary>
    public int GetDisconnectCount(Guid playerId)
    {
        lock (_gate)
            return Find(playerId)?.DisconnectCount ?? 0;
    }

    /// <summary>The humans who are not connected, with their drop counts (see <see cref="TryRemoveDisconnected"/>).</summary>
    public IReadOnlyList<(Guid PlayerId, int DisconnectCount)> AwaySeats()
    {
        lock (_gate)
            return _players.Where(p => !p.IsBot && !p.Connected).Select(p => (p.Id, p.DisconnectCount)).ToArray();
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
            if (player is null || player.Connected || player.DisconnectCount != disconnectCount) return false;

            _players.Remove(player);
            return true;
        }
    }

    /// <summary>The player's current connection, or null while they are away (and always null for a bot).</summary>
    internal string? ConnectionOf(Guid playerId)
    {
        lock (_gate)
            return Find(playerId)?.ConnectionId;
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
            return _players.RemoveAll(p => p.Id == playerId && !p.IsBot) > 0;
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

    /// <summary>
    /// Updates host settings. Existing players are never removed: the limit cannot drop below the current count, and
    /// a game that allows fewer players than have joined cannot be picked. <paramref name="games"/> replaces the
    /// picked games (empty: the AI picks); null leaves every setting it stands for unchanged.
    /// </summary>
    public RoomSettingsError TryUpdateSettings(int? maxPlayers, bool? familyFriendly, IReadOnlyList<string>? games = null, bool? finalReveal = null,
        SaboteurMode? saboteur = null)
    {
        lock (_gate)
        {
            if (_state.Stage != NightStages.Lobby)
                return RoomSettingsError.NotInLobby;

            if (games is not null && (games.Distinct().Count() != games.Count || games.Any(id => _games.All(g => g.Id != id))))
                return RoomSettingsError.UnknownGame;

            IReadOnlyList<string> picked = games?.ToArray() ?? _settings.Games;
            (int min, int cap) = LimitsFor(options, _games, picked);
            if (min > cap) return RoomSettingsError.GamesDoNotFit;
            if (_players.Count > cap) return RoomSettingsError.TooManyPlayersForGames;

            int limit;
            if (maxPlayers is { } max)
            {
                if (max > cap) return RoomSettingsError.AboveServerMaximum;
                if (max < min) return RoomSettingsError.BelowMinimum;
                if (max < _players.Count) return RoomSettingsError.BelowPlayerCount;
                limit = max;
            }
            else
            {
                // New games may allow more or fewer players: a room at its old maximum follows the new one.
                int oldCap = LimitsFor(options, _games, _settings.Games).Max;
                limit = _settings.MaxPlayers >= oldCap ? cap : Math.Clamp(_settings.MaxPlayers, Math.Max(min, _players.Count), cap);
            }

            _settings = _settings with
            {
                MaxPlayers = limit,
                FamilyFriendly = familyFriendly ?? _settings.FamilyFriendly,
                Games = picked,
                FinalReveal = finalReveal ?? _settings.FinalReveal,
                Saboteur = saboteur ?? _settings.Saboteur
            };
            return RoomSettingsError.None;
        }
    }
}
