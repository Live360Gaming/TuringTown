using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

/// <summary>Turing Town in a game night (see <see cref="TuringTownEngine"/>).</summary>
public sealed class TuringTownModule(
    IBotMemoryStore memory,
    IGameArchive archive,
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<TuringTownOptions> options,
    IConfiguration configuration,
    ILoggerFactory loggerFactory) : IGameModule
{
    /// <summary>1 bot for up to 4 humans, 2 for more (see <see cref="TuringTownEngine.BotCountFor"/>).</summary>
    public static SeatRules SeatRules { get; } = new(0, TuringTownEngine.BotCountFor);

    /// <summary>The game's id: its folder under game/src/minigames and the <c>id</c> in its game.json.</summary>
    public const string Id = "turing-town";

    public string GameId => Id;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context)
    {
        TuringTownOptions tuned = options.Value.Clone();
        // Unless the settings say otherwise, bots pace their chat to the humans only when the night runs on the real AI.
        tuned.BotPaceToHumans ??= context.Agents.UsesAi;
        // The win bonus used to be a night setting; a deployment that still sets it there keeps its value.
        tuned.WinPoints ??= configuration.GetValue<int?>("GameNight:TuringTownWinPoints");

        return new TuringTownEngine(context.Room, context.Agents.Agent, context.Agents.Questions, memory, archive, contentFilter,
            broadcaster, time, tuned, loggerFactory.CreateLogger<TuringTownEngine>(), night: context.Night, host: context.Agents.Host);
    }
}
