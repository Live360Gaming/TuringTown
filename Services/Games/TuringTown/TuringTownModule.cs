using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

/// <summary>Turing Town in a game night (see <see cref="TuringTownEngine"/>).</summary>
public sealed class TuringTownModule(
    AiAgent<IBotAgent> bots,
    AiAgent<IQuestionGenerator> questions,
    AiAgent<IShowHost> showHost,
    IBotMemoryStore memory,
    IGameArchive archive,
    IContentFilter contentFilter,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<TuringTownOptions> options,
    IRandomSource random,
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
        tuned.BotPaceToHumans ??= context.Ai.UsesAi;
        // The win bonus used to be a night setting; a deployment that still sets it there keeps its value.
        tuned.WinPoints ??= configuration.GetValue<int?>("GameNight:TuringTownWinPoints");

        return new TuringTownEngine(context.Room, bots.For(context.Ai), questions.For(context.Ai), memory, archive, contentFilter,
            broadcaster, time, tuned, loggerFactory.CreateLogger<TuringTownEngine>(), night: context.Night, host: showHost.For(context.Ai), random: random);
    }

    /// <summary>Turing Town's bots, onboarding questions and show host, each with its offline stand-in.</summary>
    public static void AddServices(IServiceCollection services)
    {
        services.AddAiCalls(TuringTownAiCalls.All);

        // The opt-in transcript archive (Storage:ArchiveTranscripts, off by default).
        services.AddSingleton<IGameArchive>(sp =>
        {
            StorageOptions storage = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
            if (!storage.ArchiveTranscripts) return new NullGameArchive();
            return storage.Provider switch
            {
                StorageProvider.AzureBlob => BlobGameArchive.Create(storage.Blob),
                StorageProvider.LocalFile => new FileGameArchive(
                    Path.Combine(sp.GetRequiredService<IHostEnvironment>().ContentRootPath, "transcripts"),
                    sp.GetRequiredService<ILogger<FileGameArchive>>()),
                _ => new InMemoryGameArchive()
            };
        });
        services.AddSingleton<ScriptedBotAgent>();
        services.AddSingleton<IBotAgent>(sp => sp.GetRequiredService<ScriptedBotAgent>());
        services.AddSingleton<BuiltInQuestionGenerator>();
        services.AddSingleton<IQuestionGenerator>(sp => sp.GetRequiredService<BuiltInQuestionGenerator>());

        services.AddAiAgent<IBotAgent>(sp => sp.GetRequiredService<ScriptedBotAgent>(), (ai, scripted) => new FallbackBotAgent(
            new FoundryBotAgent(ai.Llm, ai.Get<IBotMemoryStore>(), ai.Prompts, ai.Options, ai.Logs.CreateLogger<FoundryBotAgent>()),
            scripted,
            new AgentTimeouts(ai.Wait(TuringTownAiCalls.Chat), ai.Wait(TuringTownAiCalls.Vote), ai.Wait(TuringTownAiCalls.Onboarding),
                ai.Wait(TuringTownAiCalls.RoundNotes)),
            ai.Logs.CreateLogger<FallbackBotAgent>()));
        services.AddAiAgent<IQuestionGenerator>(sp => sp.GetRequiredService<BuiltInQuestionGenerator>(), (ai, scripted) => new FallbackQuestionGenerator(
            new FoundryQuestionGenerator(ai.Llm, ai.Prompts, ai.Options),
            scripted, ai.Wait(TuringTownAiCalls.Questions), ai.Logs.CreateLogger<FallbackQuestionGenerator>()));
        // The scripted host holds no state, so one serves every game.
        services.AddAiAgent<IShowHost>(_ => new ScriptedShowHost(), (ai, _) => new FallbackShowHost(
            new FoundryShowHost(ai.Llm, ai.Prompts, ai.Options),
            ai.Wait(TuringTownAiCalls.Show), ai.Wait(TuringTownAiCalls.ShowTopic), ai.Logs.CreateLogger<FallbackShowHost>()));
    }
}
