using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>Witty Bits in a game night (see <see cref="WittyBitsEngine"/>).</summary>
public sealed class WittyBitsModule(
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<WittyBitsOptions> options,
    ILoggerFactory loggerFactory) : IGameModule
{
    /// <summary>At least four players, so every matchup has someone to vote on it; bots fill the gap.</summary>
    public static SeatRules SeatRules { get; } = new(4, _ => 0);

    /// <summary>The game's id: its folder under game/src/minigames and the <c>id</c> in its game.json.</summary>
    public const string Id = "witty-bits";

    public string GameId => Id;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context) =>
        new WittyBitsEngine(context.Room, context.Agents.WittyAgent, context.Agents.WittyPrompts, contentFilter, broadcaster, time,
            options.Value.Clone(), loggerFactory.CreateLogger<WittyBitsEngine>(), context.Night);
}
