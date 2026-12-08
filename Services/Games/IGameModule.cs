using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// One game a night can play, as the night sees it: its id, the seats it needs, and how to make its engine. Each game
/// registers one module (see <see cref="GameRegistration.AddGames"/>), so the night, the coordinator and the hub never
/// name a game. What the planner is told about the game (its title and blurb) comes from the game's
/// <c>data/game.json</c> (see <see cref="GameDefinitions"/>).
/// </summary>
public interface IGameModule
{
    /// <summary>The <see cref="GameState.GameId"/> the game's engine broadcasts (its module's <c>Id</c>; the night's own is <see cref="GameIds.Night"/>).</summary>
    string GameId { get; }

    /// <summary>How many seats, and how many of them bots, the game needs.</summary>
    SeatRules Seats { get; }

    /// <summary>A fresh engine for one game, on the night's room and AI.</summary>
    IGameEngine Create(GameContext context);

    /// <summary>
    /// Registers what the game needs besides its module and options: its AI agents (<see cref="AiRegistration.AddAiAgent{T}"/>)
    /// and the kinds of model call they make (<see cref="AiRegistration.AddAiCalls"/>). Called once by
    /// <see cref="GameRegistrationBuilder.Add{TModule, TOptions}"/>, so the game's one registration line brings all of it.
    /// </summary>
    static virtual void AddServices(IServiceCollection services)
    {
    }
}

/// <summary>
/// What one game of a night is played with: the room (its seats are already filled), whether the night runs on the real
/// AI (a module picks its agents with <see cref="AiAgent{T}.For"/>), and the night's shared memory.
/// </summary>
public sealed record GameContext(Room Room, NightAi Ai, NightContext Night);

/// <summary>
/// The seats a game needs. A night seats enough bots for every game it may play (see <see cref="GameCatalog.BotCountFor"/>).
/// </summary>
/// <param name="MinSeats">The fewest players (humans plus bots) the game can be played with; bots fill the gap.</param>
/// <param name="MinBots">The fewest bots the game needs for a given number of humans.</param>
public sealed record SeatRules(int MinSeats, Func<int, int> MinBots)
{
    /// <summary>A game that plays with whoever is seated.</summary>
    public static SeatRules Any { get; } = new(0, _ => 0);

    /// <summary>The bots this game needs for <paramref name="humans"/> humans.</summary>
    public int BotsFor(int humans) => Math.Max(MinBots(humans), Math.Max(0, MinSeats - humans));
}
