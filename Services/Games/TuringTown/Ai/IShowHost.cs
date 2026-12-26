using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <summary>Asks the show host for the prompts of one game of Turing Town.</summary>
public sealed record ShowRequest(ContentPolicy Policy, int Count);

/// <param name="Answers">What the room wrote so far, with no names. Untrusted player text.</param>
public sealed record TopicRequest(ContentPolicy Policy, IReadOnlyList<string> Answers);

/// <summary>
/// The AI that writes the prompts. It is <b>not a player</b>: it is never told a role, an author or how a game is decided.
/// The engine checks everything it writes and falls back to the built-in prompts.
/// </summary>
public interface IShowHost
{
    /// <summary>The game's prompts. Fewer than asked for is fine: the engine fills up with built-in ones.</summary>
    Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct);

    /// <summary>A last prompt that follows from what the room wrote tonight, or null to keep the planned one.</summary>
    Task<string?> TopicAsync(TopicRequest request, CancellationToken ct);
}

/// <summary>The offline host: hand-written prompts, picked at random.</summary>
public sealed class ScriptedShowHost : IShowHost
{
    public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(TownPrompts.Shuffled(request.Policy).Take(request.Count).ToArray());

    public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>Runs the real host but never lets it stall a game: on a timeout or error the engine uses the built-in prompts.</summary>
public sealed class FallbackShowHost(IShowHost primary, TimeSpan planTimeout, TimeSpan topicTimeout, ILogger? logger = null) : IShowHost
{
    private readonly ILogger _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) =>
        AiFallback.RunAsync("show_plan", planTimeout, t => primary.PlanAsync(request, t), _ => Task.FromResult<IReadOnlyList<string>>([]), _logger, ct);

    public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) =>
        AiFallback.RunAsync("show_topic", topicTimeout, t => primary.TopicAsync(request, t), _ => Task.FromResult<string?>(null), _logger, ct);
}
