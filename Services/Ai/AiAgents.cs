using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Ai;

/// <summary>
/// What one game night runs on: the real AI or the scripted agents, chosen once for the whole night (see
/// <see cref="NightAiSelector"/>), so a budget running out never changes the bots mid-game. <paramref name="Lease"/>, when
/// set, holds the night's place in the AI budget and is disposed when the night ends.
/// </summary>
public sealed record NightAi(bool UsesAi, IDisposable? Lease = null)
{
    public static NightAi Scripted { get; } = new(false);
}

/// <summary>
/// Picks the AI for each new night: the real AI while the limits allow, otherwise the offline scripted agents.
/// </summary>
public sealed class NightAiSelector(IOptions<AiOptions> options, AiBudget budget)
{
    public NightAi Select() =>
        options.Value.Provider == AiProvider.Foundry && budget.TryReserveGame(out IDisposable? lease) ? new NightAi(true, lease) : NightAi.Scripted;
}

/// <summary>
/// One AI role a game uses (a bot, a question writer), with its scripted stand-in. A game registers each with
/// <see cref="AiRegistration.AddAiAgent{T}"/>, takes it in its module's constructor, and asks it
/// <see cref="For"/> the night. The real agent is made the first time a night uses it.
/// </summary>
public sealed class AiAgent<T> where T : class
{
    private readonly Lazy<T>? _ai;

    public AiAgent(T scripted, Func<T>? ai = null)
    {
        Scripted = scripted;
        _ai = ai is null ? null : new Lazy<T>(ai);
    }

    /// <summary>The offline agent, also every real agent's fallback.</summary>
    public T Scripted { get; }

    /// <summary>The agent a night runs on: the real one when the night uses the AI and the provider has one.</summary>
    public T For(NightAi night) => night.UsesAi && _ai is not null ? _ai.Value : Scripted;
}

/// <summary>What a game needs to build its real agents: the shared model client, the prompts, the settings and logs.</summary>
public sealed class AiKit(IServiceProvider services)
{
    /// <summary>The one model client every agent shares (budget, limits and circuit breaker included).</summary>
    public ILlmClient Llm => services.GetRequiredService<ILlmClient>();

    public BotPrompts Prompts => services.GetRequiredService<BotPrompts>();

    public IOptions<AiOptions> Options => services.GetRequiredService<IOptions<AiOptions>>();

    public ILoggerFactory Logs => services.GetRequiredService<ILoggerFactory>();

    public TService Get<TService>() where TService : notnull => services.GetRequiredService<TService>();

    /// <summary>How long a fallback waits for <paramref name="call"/>: a moment after the client's own timeout, so the client reports the timeout first.</summary>
    public TimeSpan Wait(AiCall call) => Options.Value.Calls.Get(call).Timeout + TimeSpan.FromSeconds(1);
}

public static class AiRegistration
{
    /// <summary>
    /// The "Ai" settings: the defaults of every registered <see cref="AiCall"/> first, then the section bound over them,
    /// so <c>Ai:Calls:Chat:TimeoutMs</c> changes that one value and keeps the rest of Chat's defaults.
    /// </summary>
    public static OptionsBuilder<AiOptions> AddAiOptions(this IServiceCollection services, IConfiguration section) =>
        services.AddOptions<AiOptions>()
            .Configure<IEnumerable<AiCall>>((options, calls) => options.Calls.AddDefaults(calls))
            .Bind(section);

    /// <summary>Declares kinds of model calls a game makes, with their defaults (see <see cref="AiCall"/>).</summary>
    public static IServiceCollection AddAiCalls(this IServiceCollection services, params AiCall[] calls)
    {
        foreach (AiCall call in calls) services.AddSingleton(call);
        return services;
    }

    /// <summary>
    /// Registers an <see cref="AiAgent{T}"/>: <paramref name="scripted"/> always, and <paramref name="real"/> (given the
    /// kit and the scripted agent, its usual fallback) when the provider is a real model.
    /// </summary>
    public static IServiceCollection AddAiAgent<T>(this IServiceCollection services, Func<IServiceProvider, T> scripted, Func<AiKit, T, T> real)
        where T : class
    {
        services.TryAddSingleton(sp =>
        {
            T offline = scripted(sp);
            bool usesModel = sp.GetRequiredService<IOptions<AiOptions>>().Value.Provider == AiProvider.Foundry;
            return new AiAgent<T>(offline, usesModel ? () => real(new AiKit(sp), offline) : null);
        });
        return services;
    }
}
