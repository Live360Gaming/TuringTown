using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

/// <summary>Shout Out in a game night (see <see cref="ShoutOutEngine"/>).</summary>
public sealed class ShoutOutModule(
    AiAgent<ITriviaGenerator> trivia,
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<ShoutOutOptions> options,
    IRandomSource random,
    ILoggerFactory loggerFactory,
    ISpeechSynthesizer speech) : IGameModule
{
    /// <summary>Plays with whoever is seated.</summary>
    public static SeatRules SeatRules => SeatRules.Any;

    /// <summary>The game's id: its folder under game/src/minigames and the <c>id</c> in its game.json.</summary>
    public const string Id = "shout-out";

    public string GameId => Id;

    public SeatRules Seats => SeatRules;

    public IGameEngine Create(GameContext context) =>
        new ShoutOutEngine(context.Room, trivia.For(context.Ai), contentFilter, broadcaster, time,
            options.Value.Clone(), loggerFactory.CreateLogger<ShoutOutEngine>(), context.Night, random, speech);

    /// <summary>Shout Out's trivia writer, with the built-in questions as its offline stand-in.</summary>
    public static void AddServices(IServiceCollection services)
    {
        services.AddAiCalls(ShoutOutAiCalls.All);
        services.AddSingleton<BuiltInTrivia>();
        // The fallback waits for both calls: the writing and the check that answers each question cold.
        services.AddAiAgent<ITriviaGenerator>(sp => sp.GetRequiredService<BuiltInTrivia>(), (ai, _) => new FallbackTriviaGenerator(
            new FoundryTriviaGenerator(ai.Llm, ai.Prompts, ai.Options),
            ai.Wait(ShoutOutAiCalls.Trivia) + ai.Wait(ShoutOutAiCalls.TriviaCheck), ai.Logs.CreateLogger<FallbackTriviaGenerator>(),
            ai.Wait(ShoutOutAiCalls.TriviaCategories)));
    }
}
