using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TuringTown.Services.Ai;

/// <summary>How long each kind of call may take before the fallback answers instead.</summary>
public sealed record AgentTimeouts(TimeSpan Chat, TimeSpan Answer);

/// <summary>
/// Runs the real agent but never lets it stall the game: on a timeout or any error the call gives nothing. Cancellation by
/// the caller still propagates.
/// <list type="bullet">
/// <item>A card: null, and the engine writes a scripted one if the writing time runs out (it may ask again before that).</item>
/// <item>Chat: <b>silence</b>. A canned line in the middle of an AI conversation is itself a tell, and a quiet turn
/// costs nothing.</item>
/// </list>
/// </summary>
public sealed class FallbackBotAgent(IBotAgent primary, AgentTimeouts timeouts, ILogger? logger = null) : IBotAgent
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct) =>
        Run("answer", timeouts.Answer, c => primary.WriteAnswerAsync(request, c), ct);

    public Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct) =>
        Run("chat", timeouts.Chat, c => primary.NextChatMessageAsync(request, c), ct);

    private Task<string?> Run(string kind, TimeSpan timeout, Func<CancellationToken, Task<string?>> call, CancellationToken ct) =>
        AiFallback.RunAsync(kind, timeout, call, _ => Task.FromResult<string?>(null), _logger, ct);
}
