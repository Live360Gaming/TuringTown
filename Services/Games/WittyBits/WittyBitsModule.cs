using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

/// <summary>Witty Bits in a game night (see <see cref="WittyBitsEngine"/>).</summary>
public sealed class WittyBitsModule(
    AiAgent<IWittyBotAgent> bots,
    AiAgent<IWittyPromptGenerator> prompts,
    AiAgent<IWittyNarrator> narrator,
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<WittyBitsOptions> options,
    IRandomSource random,
    ISpeechSynthesizer speech,
    ILoggerFactory loggerFactory) : IGameModule
{
    /// <summary>At least four players, so every matchup has someone to vote on it; bots fill the gap.</summary>
    public static SeatRules SeatRules { get; } = new(4, _ => 0);

    /// <summary>The game's id: its folder under game/src/minigames and the <c>id</c> in its game.json.</summary>
    public const string Id = "witty-bits";

    public string GameId => Id;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context) =>
        new WittyBitsEngine(context.Room, bots.For(context.Ai), prompts.For(context.Ai), contentFilter, broadcaster, time,
            options.Value.Clone(), loggerFactory.CreateLogger<WittyBitsEngine>(), context.Night, random, narrator.For(context.Ai), speech);

    /// <summary>Witty Bits' bots, prompt writer and narrator, each with its offline stand-in.</summary>
    public static void AddServices(IServiceCollection services)
    {
        services.AddAiCalls(WittyBitsAiCalls.All);
        services.AddSingleton<ScriptedWittyBotAgent>();
        services.AddSingleton<BuiltInWittyPrompts>();

        services.AddAiAgent<IWittyBotAgent>(sp => sp.GetRequiredService<ScriptedWittyBotAgent>(), (ai, scripted) => new FallbackWittyBotAgent(
            new FoundryWittyBotAgent(ai.Llm, ai.Prompts, ai.Options),
            scripted, ai.Wait(WittyBitsAiCalls.WittyAnswer), ai.Wait(WittyBitsAiCalls.WittyVote), ai.Logs.CreateLogger<FallbackWittyBotAgent>(),
            ai.Wait(WittyBitsAiCalls.WittyChat)));
        services.AddAiAgent<IWittyPromptGenerator>(sp => sp.GetRequiredService<BuiltInWittyPrompts>(), (ai, _) => new FallbackWittyPromptGenerator(
            new FoundryWittyPromptGenerator(ai.Llm, ai.Prompts, ai.Options),
            ai.Wait(WittyBitsAiCalls.WittyPrompts), ai.Logs.CreateLogger<FallbackWittyPromptGenerator>()));
        services.AddAiAgent<IWittyNarrator>(_ => new SilentWittyNarrator(), (ai, _) => new FallbackWittyNarrator(
            new FoundryWittyNarrator(ai.Llm, ai.Prompts, ai.Options),
            ai.Wait(WittyBitsAiCalls.WittyNarrator), ai.Logs.CreateLogger<FallbackWittyNarrator>()));
    }
}
