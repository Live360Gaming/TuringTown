using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>Shout Out in a game night (see <see cref="ShoutOutEngine"/>).</summary>
public sealed class ShoutOutModule(
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<ShoutOutOptions> options,
    ILoggerFactory loggerFactory) : IGameModule
{
    /// <summary>Plays with whoever is seated.</summary>
    public static SeatRules SeatRules => SeatRules.Any;

    public string GameId => GameIds.ShoutOut;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context) =>
        new ShoutOutEngine(context.Room, context.Agents.Trivia ?? new BuiltInTrivia(), contentFilter, broadcaster, time,
            options.Value.Clone(), loggerFactory.CreateLogger<ShoutOutEngine>(), context.Night);
}
