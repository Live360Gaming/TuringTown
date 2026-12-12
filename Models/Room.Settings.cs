namespace TuringTown.Models;

// A room's settings and player limits: what the host picks in the lobby (the games, the player limit, Family Friendly,
// the final reveal, the Saboteur), the limits the picked games allow, and the snapshot clients get of it (RoomChanged).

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

public partial class Room
{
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

    public RoomSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            (int min, int max) = LimitsFor(_options, _games, _settings.Games);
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
            (int min, int cap) = LimitsFor(_options, _games, picked);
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
                int oldCap = LimitsFor(_options, _games, _settings.Games).Max;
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
