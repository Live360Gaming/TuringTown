using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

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
        // The games' dice (see IRandomSource).
        services.TryAddSingleton<IRandomSource>(CryptoRandomSource.Instance);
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
        services.AddOptions<TOptions>().Bind(configuration.GetSection(optionsSection)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<IValidateOptions<TOptions>>(new NonNegativeOptionsValidator<TOptions>(optionsSection));
        services.AddSingleton(new GameOptionsSection(optionsSection, typeof(TOptions)));
        services.AddSingleton<IGameModule, TModule>();
        TModule.AddServices(services);
        return this;
    }
}

/// <summary>
/// A registered game's settings section and the options type bound from it, one per <see cref="GameRegistrationBuilder.Add{TModule, TOptions}"/>
/// call, so code that lists every setting (the settings golden test) finds a new game's without naming it.
/// </summary>
public sealed record GameOptionsSection(string Section, Type Options);
