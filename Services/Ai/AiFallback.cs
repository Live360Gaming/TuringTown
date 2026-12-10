using Microsoft.Extensions.Logging;

namespace TuringTown.Services.Ai;

/// <summary>What an AI call gave back: its value, or nothing because it timed out or failed.</summary>
public readonly record struct AiAttempt<T>(bool Ok, T? Value)
{
    public static AiAttempt<T> Failed => new(false, default);
}

/// <summary>
/// The one way a game calls the AI without letting it stall: a time limit that also holds for a call that ignores its
/// token, and on a timeout or any error a logged warning and a count in <see cref="AiMetrics.Fallbacks"/>, so the
/// caller can answer with its built-in content. Cancellation by the caller still propagates.
/// </summary>
public static class AiFallback
{
    public static async Task<AiAttempt<T>> TryAsync<T>(string kind, TimeSpan timeout, Func<CancellationToken, Task<T>> call, ILogger logger, CancellationToken ct)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            // WaitAsync as well, so a call that ignores its token still cannot stall the game.
            return new AiAttempt<T>(true, await call(limit.Token).WaitAsync(limit.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Count(kind);
            if (ex is OperationCanceledException)
                logger.LogWarning("The AI call {Kind} timed out after {Timeout}s, using the built-in content", kind, timeout.TotalSeconds);
            else
                logger.LogWarning(ex, "The AI call {Kind} failed ({Error}), using the built-in content", kind, ex.GetType().Name);
            return AiAttempt<T>.Failed;
        }
    }

    /// <summary>Runs <paramref name="call"/>, or <paramref name="backup"/> if it timed out or failed.</summary>
    public static async Task<T> RunAsync<T>(string kind, TimeSpan timeout, Func<CancellationToken, Task<T>> call, Func<CancellationToken, Task<T>> backup,
        ILogger logger, CancellationToken ct)
    {
        AiAttempt<T> attempt = await TryAsync(kind, timeout, call, logger, ct);
        return attempt.Ok ? attempt.Value! : await backup(ct);
    }

    /// <summary>Counts a fallback the caller decided on itself (an answer that came back but was not usable).</summary>
    public static void Count(string kind) => AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", kind));
}
