using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TuringTown.Services.Games;

/// <summary>
/// Registers the games a night can play. Each game is one <see cref="IGameModule"/> plus its options section:
/// <code>
/// services.AddGames(configuration, games => games
///     .Add&lt;TuringTownModule, TuringTownOptions&gt;(TuringTownOptions.SectionName)
///     .Add&lt;WittyBitsModule, WittyBitsOptions&gt;(WittyBitsOptions.SectionName));
/// </code>
/// </summary>
public static class GameRegistration
{
    public static IServiceCollection AddGames(this IServiceCollection services, IConfiguration configuration, Action<GameRegistrationBuilder> games)
    {
        games(new GameRegistrationBuilder(services, configuration));
        // Which games a night may play: the "enabled" flag in each minigame's data/game.json.
        services.TryAddSingleton(_ => GameDefinitions.FromEmbeddedData());
        services.TryAddSingleton<GameCatalog>();
        return services;
    }
}

public sealed class GameRegistrationBuilder(IServiceCollection services, IConfiguration configuration)
{
    /// <summary>Adds a game, with its options bound from the configuration section <paramref name="optionsSection"/>.</summary>
    public GameRegistrationBuilder Add<TModule, TOptions>(string optionsSection)
        where TModule : class, IGameModule
        where TOptions : class
    {
        services.Configure<TOptions>(configuration.GetSection(optionsSection));
        services.AddSingleton<IGameModule, TModule>();
        TModule.AddServices(services);
        return this;
    }
}
