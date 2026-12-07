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
    NotAllReady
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
    UnknownCharacter,
    Taken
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
public class Room(RoomCode rc, GameOptions options, IReadOnlyList<LobbyGame>? games = null)
{
    private readonly IReadOnlyList<LobbyGame> _games = games ?? [];

    /// <summary>
    /// The code used to join the room.
    /// </summary>
    public RoomCode Code { get; } = rc;

    /// <summary>The goodbye line the last game night here ended on, so the next one picks another.</summary>
    internal string? LastGoodbye { get; set; }

    /// <summary>
    /// Secret identifying the host. Required to change settings.
    /// </summary>
    public string HostToken { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// The players currently in the game. Humans join in the lobby, bots are added when the game starts.
    /// </summary>
    private readonly List<Player> _players = new();

    private GameState _state = GameState.InLobby(GameIds.Night);

    // New sessions default to the most players every game allows.
    private RoomSettings _settings = new(LimitsFor(options, games ?? [], []).Max, FamilyFriendly: true);

    /// <summary>
    /// The content policy other systems should apply to anything generated for this room.
    /// </summary>
    public ContentPolicy ContentPolicy
    {
        get
        {
            lock (this)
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
            lock (this)
                return _state;
        }
    }

    public bool IsHost(string? token) =>
        token is not null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(HostToken));

    public RoomSnapshot GetSnapshot()
    {
        lock (this)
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

    private static RoomPhase PhaseOf(GameState state) => state.Stage == Stage.Lobby ? RoomPhase.Lobby : RoomPhase.InGame;

    /// <summary>
    /// Adds a new player if the room is in the lobby and below its player limit.
    /// </summary>
    public bool TryAddPlayer(out Player? player, out RoomJoinError error)
    {
        // The check and the add share one lock so the limit can never be exceeded by concurrent joins.
        lock (this)
        {
            if (_state.Stage != Stage.Lobby)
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
            CharacterId = Characters.PickRandom(_players.Select(p => p.CharacterId)),
            Alias = alias,
            Color = color,
            IsBot = isBot,
            // Bots are always "online"; there is no connection to lose.
            Connected = isBot
        };
    }

    /// <summary>
    /// Looks up a player by id, verifying their secret token.
    /// </summary>
    public bool TryGetPlayer(Guid id, string? token, out Player? player)
    {
        lock (this)
        {
            player = _players.FirstOrDefault(p => p.Id == id && !p.IsBot);
            if (player is null || token is null || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(player.Token)))
            {
                player = null;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Lets a player in the lobby switch to a character nobody else has chosen. Choosing your own is a no-op.
    /// </summary>
    public CharacterChangeError TryChangeCharacter(Guid playerId, string characterId)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby) return CharacterChangeError.NotInLobby;
            if (!Characters.All.Contains(characterId)) return CharacterChangeError.UnknownCharacter;

            Player? player = _players.FirstOrDefault(p => p.Id == playerId && !p.IsBot);
            if (player is null) return CharacterChangeError.UnknownCharacter;
            if (player.CharacterId == characterId) return CharacterChangeError.None;
            if (_players.Any(p => p.CharacterId == characterId)) return CharacterChangeError.Taken;

            player.CharacterId = characterId;
            return CharacterChangeError.None;
        }
    }

    /// <summary>
    /// Sets a player's lobby ready flag.
    /// </summary>
    public ReadyError TrySetReady(Guid playerId, bool ready)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby) return ReadyError.NotInLobby;

            Player? player = _players.FirstOrDefault(p => p.Id == playerId && !p.IsBot);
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
        lock (this)
            return _players.FirstOrDefault(p => !p.IsBot)?.Id == playerId;
    }

    /// <summary>
    /// Moves the room out of the lobby once enough humans have joined and all are ready, and seats the bots. The same
    /// seats play every game of the night.
    /// </summary>
    /// <param name="botCountFor">How many bots to add for the given number of humans.</param>
    public RoomStartError TryStart(Func<int, int> botCountFor)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby) return RoomStartError.NotInLobby;

            int humans = _players.Count;
            if (humans < LimitsFor(options, _games, _settings.Games).Min) return RoomStartError.NotEnoughPlayers;
            if (_players.Any(p => !p.Ready)) return RoomStartError.NotAllReady;

            int bots = botCountFor(humans);
            for (int i = 0; i < bots; i++)
                _players.Add(NewPlayer(isBot: true));

            _state = new GameState(GameIds.Night, Stage.Planning, 0, 0, null, null);
            return RoomStartError.None;
        }
    }

    /// <summary>
    /// Replaces the current state and returns it.
    /// </summary>
    internal GameState SetState(GameState state)
    {
        lock (this)
        {
            _state = state;
            return state;
        }
    }

    /// <summary>
    /// Changes the state only if the room is still in <paramref name="expected"/>, so a late call can never
    /// overwrite a stage the game has already moved on from.
    /// </summary>
    internal bool TryUpdateState(Stage expected, Func<GameState, GameState> change, out GameState state)
    {
        lock (this)
        {
            if (_state.Stage != expected)
            {
                state = _state;
                return false;
            }

            _state = change(_state);
            state = _state;
            return true;
        }
    }

    /// <summary>
    /// Everyone in the room, sorted by alias so that seat order never gives a bot away.
    /// </summary>
    public IReadOnlyList<PlayerInfo> GetRoster()
    {
        lock (this)
            return _players.OrderBy(p => p.Alias, StringComparer.Ordinal).Select(ToSeat).Select(s => s.ToInfo()).ToArray();
    }

    /// <summary>
    /// A server-side copy of every seat, including the secret role.
    /// </summary>
    internal IReadOnlyList<PlayerSeat> GetSeats()
    {
        lock (this)
            return _players.OrderBy(p => p.Alias, StringComparer.Ordinal).Select(ToSeat).ToArray();
    }

    internal bool TryGetSeat(Guid id, out PlayerSeat seat)
    {
        lock (this)
        {
            Player? player = _players.FirstOrDefault(p => p.Id == id);
            seat = player is null ? default : ToSeat(player);
            return player is not null;
        }
    }

    // Must be called with the lock held (the leader is the first human in join order).
    private PlayerSeat ToSeat(Player p) => new(p.Id, p.Alias, p.Color, p.CharacterId, p.IsBot, p.Alive, p.Connected,
        p.Ready, !p.IsBot && _players.FirstOrDefault(x => !x.IsBot) == p);

    /// <summary>
    /// Marks the player as connected through the given hub connection (a newer connection replaces an older one).
    /// </summary>
    public void SetConnected(Guid playerId, string connectionId)
    {
        lock (this)
        {
            Player? player = _players.FirstOrDefault(p => p.Id == playerId);
            if (player is null) return;
            player.ConnectionId = connectionId;
            player.Connected = true;
        }
    }

    /// <summary>
    /// Marks the player as disconnected, but only if <paramref name="connectionId"/> is still their current
    /// connection (a refresh opens the new connection before the old one reports closing).
    /// </summary>
    /// <returns>True if the roster changed.</returns>
    public bool SetDisconnected(Guid playerId, string connectionId)
    {
        lock (this)
        {
            Player? player = _players.FirstOrDefault(p => p.Id == playerId);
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
        lock (this)
            return _players.FirstOrDefault(p => p.Id == playerId)?.DisconnectCount ?? 0;
    }

    /// <summary>
    /// Frees the seat of a human who dropped out in the lobby and has not come back since
    /// (<paramref name="disconnectCount"/> is the drop the timer was started for).
    /// </summary>
    /// <returns>True if the player was removed.</returns>
    public bool TryRemoveDisconnected(Guid playerId, int disconnectCount)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby) return false;

            Player? player = _players.FirstOrDefault(p => p.Id == playerId && !p.IsBot);
            if (player is null || player.Connected || player.DisconnectCount != disconnectCount) return false;

            _players.Remove(player);
            return true;
        }
    }

    /// <summary>The player's current connection, or null while they are away (and always null for a bot).</summary>
    internal string? ConnectionOf(Guid playerId)
    {
        lock (this)
            return _players.FirstOrDefault(p => p.Id == playerId)?.ConnectionId;
    }

    /// <summary>
    /// A human leaves the lobby on purpose (the Leave button): the seat is freed at once, with no grace period. If
    /// they were the leader, the next human to have joined becomes the leader.
    /// </summary>
    /// <returns>True if the player was removed.</returns>
    public bool TryRemovePlayer(Guid playerId)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby) return false;
            return _players.RemoveAll(p => p.Id == playerId && !p.IsBot) > 0;
        }
    }

    /// <summary>
    /// Votes a player out. They stay in the room as a spectator.
    /// </summary>
    internal void Eliminate(Guid playerId)
    {
        lock (this)
        {
            Player? player = _players.FirstOrDefault(p => p.Id == playerId);
            if (player is not null) player.Alive = false;
        }
    }

    /// <summary>
    /// Brings every seat back into play, so a player voted out in one game plays the next.
    /// </summary>
    internal void ReviveAll()
    {
        lock (this)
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
        lock (this)
        {
            _players.RemoveAll(p => p.IsBot);
            foreach (Player player in _players)
            {
                player.Alive = true;
                player.Ready = false;
            }
            _state = GameState.InLobby(GameIds.Night);
        }
    }

    /// <summary>
    /// Updates host settings. Existing players are never removed: the limit cannot drop below the current count, and
    /// a game that allows fewer players than have joined cannot be picked. <paramref name="games"/> replaces the
    /// picked games (empty: the AI picks); null leaves every setting it stands for unchanged.
    /// </summary>
    public RoomSettingsError TryUpdateSettings(int? maxPlayers, bool? familyFriendly, IReadOnlyList<string>? games = null, bool? finalReveal = null)
    {
        lock (this)
        {
            if (_state.Stage != Stage.Lobby)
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
                FinalReveal = finalReveal ?? _settings.FinalReveal
            };
            return RoomSettingsError.None;
        }
    }
}
