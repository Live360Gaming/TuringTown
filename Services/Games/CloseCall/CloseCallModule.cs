using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Games;

/// <summary>Close Call in a game night (see <see cref="CloseCallEngine"/>). It uses no AI and reads no night facts.</summary>
public sealed class CloseCallModule(
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<CloseCallOptions> options,
    IRandomSource random,
    ILoggerFactory loggerFactory) : IGameModule
{
    /// <summary>Plays with whoever is seated.</summary>
    public static SeatRules SeatRules => SeatRules.Any;

    /// <summary>The game's id: its folder under game/src/minigames and the <c>id</c> in its game.json.</summary>
    public const string Id = "close-call";

    public string GameId => Id;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context) =>
        new CloseCallEngine(context.Room, broadcaster, time, options.Value.Clone(), loggerFactory.CreateLogger<CloseCallEngine>(), random);
}
