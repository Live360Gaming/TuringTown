using System.Text.Json.Serialization;

namespace TuringTown.Models;

/// <summary>
/// The id of the game night's own screens. Clients pick the scenes for a state by its id
/// (<c>&lt;GameId&gt;&lt;Role&gt;&lt;Stage&gt;</c>, see core/director.js); each game's id is its module's <c>Id</c>.
/// </summary>
public static class GameIds
{
    /// <summary>The game night itself: the lobby, Planning, the Scoreboard between games and the Finale.</summary>
    public const string Night = "game-night";
}

/// <summary>
/// What every client renders from. It is always broadcast as a full snapshot, so a late or reconnecting
/// client needs nothing else. <paramref name="Data"/> carries stage-specific content and never holds a secret
/// role before the reveal.
/// </summary>
/// <param name="GameId">Which game is running (lets the client pick the right scenes).</param>
/// <param name="Stage">The stage, one of the night's (<see cref="NightStages"/>) or one the game declares in its own
/// stages class. Clients pick the scene <c>&lt;GameId&gt;&lt;Role&gt;&lt;Stage&gt;</c>.</param>
/// <param name="Round">The game's round, starting at 1. 0 before the first round.</param>
/// <param name="Step">Free-form step within a stage (e.g. the tutorial step).</param>
/// <param name="EndsAtUtcMs">Unix milliseconds when the stage ends, or null if it has no deadline.</param>
/// <param name="PausedAtUtcMs">
/// Unix milliseconds when the host paused the game, or null while it runs. While paused the time left is
/// <c>EndsAtUtcMs - PausedAtUtcMs</c>; on resume the server pushes <paramref name="EndsAtUtcMs"/> back by the pause.
/// </param>
public sealed record GameState(string GameId, string Stage, int Round, int Step, long? EndsAtUtcMs, object? Data, long? PausedAtUtcMs = null)
{
    public static GameState InLobby(string gameId) => new(gameId, NightStages.Lobby, 0, 0, null, null);

    /// <summary>
    /// Goes up by one every time the room publishes a state (set by <see cref="Room"/>). A client keeps the highest it
    /// has seen, so a late broadcast or an older join snapshot can never take it back to an earlier screen.
    /// </summary>
    public long Seq { get; init; }

    /// <summary>
    /// Goes up by one every time a stage is entered (not on an update within the stage, such as a tutorial step or a
    /// pause). Names one occurrence of a stage, so a late call for a Scoreboard cannot act on the next Scoreboard.
    /// </summary>
    public long StageSeq { get; init; }

    /// <summary>
    /// Every bot revealed so far in this night, or null while there is none (set by <see cref="Room"/>). A bot joins
    /// this list in the very state that announces it, so a client learns who is unmasked from the state alone.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Guid>? Unmasked { get; init; }
}

/// <summary>Stage data that names a moment of its own (when buzzing opens), which moves back with the deadline after a pause.</summary>
public interface IMovesWithPause
{
    object MovedBy(long ms);
}

/// <summary>How many of the required seats have finished the stage <paramref name="StageSeq"/> (answers or votes in).</summary>
public readonly record struct ProgressInfo(long StageSeq, int Done, int Total);

/// <summary>
/// What this player already did in the current stage, sent only to them when they (re)join, so a refreshed phone shows
/// "waiting" instead of an empty form. A game that must tell a player something as the stage starts (which card is
/// theirs) sends it then too. <paramref name="Choice"/> is a vote or a pick; <paramref name="Answers"/> are
/// their own written answers (or picked ids), in the order the stage asks for them.
/// </summary>
/// <param name="Total">The player's own points so far in this game, in a stage that shows them; otherwise null.</param>
/// <param name="Place">Their place among the human players by those points (1 is first, equal points share a place). Sent
/// with <paramref name="Total"/>. It is private because bots have no points, so a public table would give them away.</param>
public sealed record YourTurn(long StageSeq, bool Submitted, string? Choice = null, IReadOnlyList<string?>? Answers = null,
    int? Total = null, int? Place = null)
{
    /// <summary>Everything the player picked, in a game where that can be more than one thing.</summary>
    public IReadOnlyList<string>? Choices { get; init; }

    /// <summary>What the round just scored earned the player.</summary>
    public int? Points { get; init; }

    /// <summary>How long the player took, in ms, or null when the time ran out on them.</summary>
    public int? TookMs { get; init; }
}

/// <summary>
/// The public view of a player. Deliberately has no token and no role.
/// </summary>
/// <remarks>
/// <paramref name="Ready"/> is the lobby "I'm ready" flag. <paramref name="Leader"/> marks the first human to join, who
/// may start the game from their phone. Neither says anything about roles.
/// </remarks>
public readonly record struct PlayerInfo(Guid Id, string Alias, string Color, string CharacterId, bool Alive, bool Connected, bool Ready, bool Leader);

/// <summary>
/// A server-side copy of a seat, including the secret role. Never serialize this.
/// </summary>
internal readonly record struct PlayerSeat(Guid Id, string Alias, string Color, string CharacterId, bool IsBot, bool Alive, bool Connected, bool Ready, bool Leader, Guid LobbyKey = default)
{
    /// <summary>The public view during a game.</summary>
    public PlayerInfo ToInfo() => new(Id, Alias, Color, CharacterId, Alive, Connected, Ready, Leader);

    /// <summary>A human secretly playing for the AI side tonight (the Saboteur).</summary>
    public bool IsSaboteur { get; init; }

    /// <summary>Whether this seat scores for the AI team: a bot, or the Saboteur.</summary>
    public bool OnAiSide => IsBot || IsSaboteur;

    /// <summary>
    /// The public view in the lobby: an anonymous seat. Bots join only when the night starts, so any name or face seen
    /// in the lobby would mark every new one at Planning as a bot. The id is the seat's lobby key, never its game id.
    /// </summary>
    public PlayerInfo ToLobbyInfo() => new(LobbyKey, string.Empty, string.Empty, string.Empty, Alive, Connected, Ready, Leader);
}

/// <param name="Mentions">Ids of the players this message @mentions (only real, seated players; never the sender).</param>
/// <param name="Round">The round it was said in. Turing Town's cards get new numbers every round, so a line about "number 2"
/// only means something next to its own round's cards.</param>
public readonly record struct ChatMessage(Guid Id, Guid PlayerId, string Alias, string Color, string CharacterId, string Text, long SentAtUtcMs, IReadOnlyList<Guid> Mentions, int Round = 0);

/// <summary>
/// The decades an era question's options can point to. An era question ("Which cartoon did you grow up with?") is a
/// single choice whose every option is typical of a decade. It never asks for an age, a year or an age range; the
/// room's answers only help the bots sound like they grew up when the humans did.
/// </summary>
public static class Eras
{
    public static readonly string[] All = ["1960s", "1970s", "1980s", "1990s", "2000s", "2010s", "2020s"];

    /// <summary>The fewest different decades an era question's options must cover.</summary>
    public const int MinDistinct = 3;

    public static bool IsValid(string? era) => era is not null && All.Contains(era);
}

/// <param name="Saboteur">This human was the night's Saboteur, secretly playing for the AI (only ever true at the Finale).</param>
public readonly record struct RoleReveal(Guid PlayerId, string Alias, bool WasBot, bool Saboteur = false);

/// <summary>
/// Something only one player is told, never broadcast: today, that they are the night's Saboteur
/// (<paramref name="Kind"/> <c>saboteur</c>). Sent to that player's connection alone, and again in their join result.
/// </summary>
/// <param name="GameId">
/// The game it belongs to: a client shows it only while that game runs. <see cref="GameIds.Night"/>: the whole night.
/// </param>
public sealed record SecretInfo(string Kind, string Title, string Text, string GameId);

/// <summary>One game of the night, as the screens name it.</summary>
public readonly record struct NightGame(string GameId, string Title);

/// <summary>
/// Data for the Planning stage. <paramref name="Order"/> is empty while the AI is still choosing, then the games in
/// the order they will be played. <paramref name="Line"/> is the AI team's short public line about its choice.
/// </summary>
public readonly record struct PlanningData(IReadOnlyList<NightGame> Order, string? Line);

/// <summary>A player's points so far tonight, by alias. Says nothing about roles.</summary>
public readonly record struct Standing(Guid PlayerId, string Alias, int Points);

/// <summary>The Humans vs AI totals.</summary>
public readonly record struct TeamTotals(int Humans, int Ai);

/// <summary>
/// Data for the Scoreboard between two games. <paramref name="Teams"/> is null while any bot is still hidden: a
/// team total could point at the bot whose points it matches.
/// </summary>
public readonly record struct ScoreboardData(
    IReadOnlyList<NightGame> Played,
    NightGame? Next,
    IReadOnlyList<Standing> Standings,
    TeamTotals? Teams);

/// <summary>Data for the Finale: who won the night (<c>Humans</c>, <c>AI</c> or <c>Tie</c>) and every role.</summary>
public readonly record struct FinaleData(
    string Winner,
    TeamTotals Teams,
    IReadOnlyList<Standing> Standings,
    IReadOnlyList<RoleReveal> Roles)
{
    /// <summary>The goodbye line after "Thanks for playing!" (a narration key), the same on every screen.</summary>
    public string? Goodbye { get; init; }

    /// <summary>The names the players gave when they joined. This is the only place they are ever sent; whoever gave none is not listed.</summary>
    public IReadOnlyList<RealName> Names { get; init; } = [];
}

/// <summary>The name a player gave when they joined, shown at the Finale (see <see cref="Player.RealName"/>).</summary>
public readonly record struct RealName(Guid PlayerId, string Name);

/// <summary>
/// Data for the Highlights before the Finale: each game's best moments, in the order the games were played, and a few
/// awards for the players, at most one each (see <see cref="Services.Games.Superlatives"/>). It names no role.
/// </summary>
public readonly record struct HighlightsData(IReadOnlyList<FinaleHighlight> Highlights, IReadOnlyList<Superlative> Superlatives);

/// <summary>A game's highlight at the Finale (see <see cref="Services.Games.Highlight"/>), with its game and the player's alias.</summary>
public readonly record struct FinaleHighlight(string GameId, string Game, string Title, string Text, string? Detail, Guid? PlayerId, string? Alias);

/// <summary>An award for one player at the Finale: "Funniest", and why.</summary>
public readonly record struct Superlative(string Title, string Reason, Guid PlayerId, string Alias);

/// <summary>
/// What a client gets back when it connects to the hub, enough to render the current screen immediately.
/// <paramref name="Unmasked"/> lists the players who have already been revealed as bots (so a refreshed screen can
/// show them as robots). It only ever holds bots whose reveal has been announced. <paramref name="Room"/> is the
/// lobby's settings and limits (also pushed as <c>RoomChanged</c>), so no screen has to poll for them.
/// State, roster, unmasked and progress are read in one go (<see cref="Models.Room.Snapshot"/>), so they always agree.
/// </summary>
public sealed record JoinResult(
    GameState State,
    IReadOnlyList<PlayerInfo> Roster,
    PlayerInfo? You,
    IReadOnlyList<ChatMessage> Transcript,
    long ServerTimeUtcMs,
    IReadOnlyList<Guid> Unmasked,
    RoomSnapshot Room,
    SecretInfo? Secret = null)
{
    /// <summary>The joining player's own seat in the lobby's anonymous roster (its lobby key), or null.</summary>
    public Guid? YouKey { get; init; }

    /// <summary>The current stage's progress, or null when the stage has none.</summary>
    public ProgressInfo? Progress { get; init; }

    /// <summary>What the joining player already did in the current stage, or null.</summary>
    public YourTurn? Yours { get; init; }
}

/// <summary>One consistent read of what a room has published (see <see cref="Room.Snapshot"/>).</summary>
public sealed record RoomPublication(GameState State, IReadOnlyList<PlayerInfo> Roster, IReadOnlyList<Guid> Unmasked, ProgressInfo? Progress);
