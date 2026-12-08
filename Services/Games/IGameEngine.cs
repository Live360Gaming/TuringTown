using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// One game of a game night (Turing Town, Witty Bits, ...). The night (<see cref="GameNight"/>) plays each engine with
/// <see cref="PlayAsync"/>. Anything more an engine can do (pause, a tutorial, a Results screen to continue from, chat,
/// secrets, ...) is an optional capability (EngineCapabilities.cs) that core finds with <c>engine is I...</c>. A game's
/// own calls (answers, votes) go to the concrete engine.
///
/// An engine never puts the room back in the lobby: when its Results stage is over it returns a
/// <see cref="GameOutcome"/> and the night decides what comes next.
/// </summary>
public interface IGameEngine : IDisposable
{
    /// <summary>The <see cref="GameState.GameId"/> this engine broadcasts (its module's <c>Id</c>; the night's own is <see cref="GameIds.Night"/>).</summary>
    string GameKey { get; }

    /// <summary>
    /// Plays the game from its first stage to the end of its Results stage. Never throws: a game that fails or is
    /// cancelled returns an outcome with <see cref="GameOutcome.Completed"/> false.
    /// </summary>
    Task<GameOutcome> PlayAsync();

    /// <summary>Stops the game early. <see cref="PlayAsync"/> then returns.</summary>
    void Cancel();
}

/// <summary>
/// How a game ended, for the night's score.
/// </summary>
/// <param name="Completed">False when the game failed or was cancelled; the night then ends.</param>
/// <param name="Winner">The side that won a team game (<c>Humans</c> or <c>Bots</c>), or null for a points game.</param>
/// <param name="SeatPoints">Points per seat for a points game (empty for a team game).</param>
/// <param name="Unmasked">Bots whose reveal was announced during the game.</param>
/// <param name="TeamPoints">Points a game earned each side directly (on top of any win bonus), or null.</param>
public sealed record GameOutcome(
    bool Completed,
    string? Winner,
    IReadOnlyDictionary<Guid, int> SeatPoints,
    IReadOnlyList<Guid> Unmasked,
    TeamTotals? TeamPoints = null)
{
    public static GameOutcome Failed { get; } = new(false, null, new Dictionary<Guid, int>(), []);

    /// <summary>
    /// Personal points a team game gives single seats (Turing Town's Imposter). They count in the standings only, never
    /// in a team's total.
    /// </summary>
    public IReadOnlyDictionary<Guid, int> BonusSeatPoints { get; init; } = new Dictionary<Guid, int>();

    /// <summary>The human who was secretly the Imposter in this game, if any (public once the game is over).</summary>
    public Guid? Imposter { get; init; }
}
