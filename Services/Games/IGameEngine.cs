using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// One game of a game night (Turing Town, Witty Bits, ...). The night (<see cref="GameNight"/>) plays each engine with
/// <see cref="PlayAsync"/>. Anything more an engine can do (pause, a tutorial, a Results screen to continue from, chat,
/// secrets, ...) is an optional capability (EngineCapabilities.cs) that core finds with <c>engine is I...</c>. A game's
/// own calls (answers, votes) go to the concrete engine.
///
/// An engine never puts the room back in the lobby: when it is over it returns a <see cref="GameResult"/> and the
/// night decides what comes next.
/// </summary>
public interface IGameEngine : IDisposable
{
    /// <summary>The <see cref="GameState.GameId"/> this engine broadcasts (its module's <c>Id</c>; the night's own is <see cref="GameIds.Night"/>).</summary>
    string GameKey { get; }

    /// <summary>
    /// Plays the game from its first stage to its last. Never throws: a game that fails or is
    /// cancelled returns a result with <see cref="GameResult.Completed"/> false.
    /// </summary>
    Task<GameResult> PlayAsync();

    /// <summary>Stops the game early. <see cref="PlayAsync"/> then returns.</summary>
    void Cancel();
}
