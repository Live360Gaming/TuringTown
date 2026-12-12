using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Ai;

/// <summary>
/// Counters for tuning the bots. They carry the kind of call, the outcome and token counts, never a prompt, a reply or
/// a role, and nothing here reaches a client.
/// </summary>
public static class AiMetrics
{
    public const string MeterName = "TuringTown.Ai";

    private static readonly Meter Meter = new(MeterName);

    public static readonly Counter<long> Calls = Meter.CreateCounter<long>("ai.calls");
    public static readonly Histogram<double> LatencyMs = Meter.CreateHistogram<double>("ai.latency_ms", "ms");
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("ai.tokens");
    public static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("ai.fallbacks");
    public static readonly Counter<long> GuardRejects = Meter.CreateCounter<long>("ai.guard_rejects");
    public static readonly Counter<long> QuestionFailures = Meter.CreateCounter<long>("questions.validation_failures");
}

/// <summary>
/// The spending and abuse limits for the real AI, shared by every game: a cap on calls in flight, calls per game, tokens
/// per day, games on the AI at once, and a circuit breaker after repeated failures. Over a limit a call throws
/// <see cref="AiUnavailableException"/> (and the caller's fallback answers), and a new game starts on the scripted bots.
/// </summary>
public sealed class AiBudget
{
    private sealed class Scope
    {
        public int Calls;
        public DateTimeOffset Last;
    }

    private sealed class Lease(AiBudget owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.ReleaseGame();
        }
    }

    private readonly AiLimits _limits;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _concurrency;
    private readonly object _lock = new();
    private readonly Dictionary<string, Scope> _scopes = [];
    private DateOnly _day;
    private long _tokensToday;
    private int _games;
    private int _failures;
    // Places held by calls the caller already gave up on at their timeout (the service never answered them).
    private int _abandoned;
    private DateTimeOffset _openUntil;

    public AiBudget(IOptions<AiOptions> options, TimeProvider time)
    {
        _limits = options.Value.Limits;
        _time = time;
        _concurrency = new SemaphoreSlim(_limits.MaxConcurrentCalls);
        _day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
    }

    public long TokensToday
    {
        get
        {
            lock (_lock)
            {
                RollDay();
                return _tokensToday;
            }
        }
    }

    public bool CircuitOpen
    {
        get
        {
            lock (_lock)
                return _time.GetUtcNow() < _openUntil;
        }
    }

    /// <summary>
    /// A new game may use the real AI only while there is room: not too many AI games at once, tokens left today, and the
    /// circuit closed. The lease must be disposed when the game ends.
    /// </summary>
    public bool TryReserveGame(out IDisposable? lease)
    {
        lock (_lock)
        {
            RollDay();
            if (_games >= _limits.MaxAiGames || _tokensToday >= _limits.DailyTokenBudget || _time.GetUtcNow() < _openUntil)
            {
                lease = null;
                return false;
            }

            _games++;
            lease = new Lease(this);
            return true;
        }
    }

    private void ReleaseGame()
    {
        lock (_lock)
            _games = Math.Max(0, _games - 1);
    }

    /// <summary>
    /// Takes a place for one call, or throws <see cref="AiUnavailableException"/> when a limit is reached. Dispose the result
    /// when the call is over. A call that waits longer than <paramref name="queueLimit"/> for a place (every place is held,
    /// for example by calls the service never answered) throws <see cref="TimeoutException"/>, so the caller falls back at
    /// once. It counts as a failure only while abandoned calls hold places (a hung service), so a hung service keeps the
    /// breaker open instead of queuing every bot behind it, while a service that is merely busy never trips it.
    /// </summary>
    public async Task<IDisposable> BeginCallAsync(string? scope, CancellationToken ct, TimeSpan? queueLimit = null)
    {
        Scope? charged = null;
        lock (_lock)
        {
            RollDay();
            DateTimeOffset now = _time.GetUtcNow();
            if (now < _openUntil) throw new AiUnavailableException("the circuit breaker is open");
            if (_tokensToday >= _limits.DailyTokenBudget) throw new AiUnavailableException("the daily token budget is used up");

            if (scope is not null)
            {
                if (!_scopes.TryGetValue(scope, out Scope? s)) _scopes[scope] = s = new Scope();
                if (s.Calls >= _limits.MaxCallsPerGame) throw new AiUnavailableException("this game used its call limit");
                s.Calls++;
                s.Last = now;
                charged = s;
                if (_scopes.Count > 2000) PruneScopes(now);
            }
        }

        bool placed;
        try
        {
            placed = await _concurrency.WaitAsync(queueLimit ?? Timeout.InfiniteTimeSpan, ct);
        }
        catch (OperationCanceledException)
        {
            Refund(charged);
            throw;
        }
        if (!placed)
        {
            Refund(charged);
            // Places held by abandoned calls mean a hung service; otherwise it is only busy, which is not a failure.
            bool hung;
            lock (_lock) hung = _abandoned > 0;
            if (hung) RecordFailure();
            throw new TimeoutException($"No place for an AI call within {queueLimit?.TotalMilliseconds:0} ms.");
        }
        return new Release(_concurrency);
    }

    // Given up while still queued for a place: it never reached the model, so it does not count against the game.
    private void Refund(Scope? charged)
    {
        if (charged is null) return;
        lock (_lock)
            charged.Calls = Math.Max(0, charged.Calls - 1);
    }

    private sealed class Release(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) semaphore.Release();
        }
    }

    public void RecordUsage(long tokens)
    {
        lock (_lock)
        {
            RollDay();
            _tokensToday += Math.Max(0, tokens);
        }
    }

    /// <summary>A call the caller gave up on at its timeout still holds its place, until <see cref="ReleaseAbandoned"/>.</summary>
    public void MarkAbandoned()
    {
        lock (_lock) _abandoned++;
    }

    /// <summary>An abandoned call ended (or was let go), so its place is free again.</summary>
    public void ReleaseAbandoned()
    {
        lock (_lock) _abandoned = Math.Max(0, _abandoned - 1);
    }

    public void RecordSuccess()
    {
        lock (_lock)
            _failures = 0;
    }

    public void RecordFailure()
    {
        lock (_lock)
        {
            if (++_failures >= _limits.CircuitFailures)
            {
                _openUntil = _time.GetUtcNow().AddSeconds(_limits.CircuitOpenSeconds);
                _failures = 0;
            }
        }
    }

    private void RollDay()
    {
        DateOnly today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        if (today == _day) return;
        _day = today;
        _tokensToday = 0;
    }

    private void PruneScopes(DateTimeOffset now)
    {
        foreach (string key in _scopes.Where(kv => now - kv.Value.Last > TimeSpan.FromHours(2)).Select(kv => kv.Key).ToArray())
            _scopes.Remove(key);
    }
}

/// <summary>
/// Puts the limits and the metrics around any <see cref="ILlmClient"/>: the budget and the circuit breaker, a timeout per
/// call, and counters for calls, latency and tokens. Prompts and replies are only logged at Debug.
/// </summary>
public sealed class GuardedLlmClient(ILlmClient inner, AiBudget budget, ILogger<GuardedLlmClient> logger) : ILlmClient
{
    /// <summary>How long past its timeout an abandoned call may keep its concurrency place before it is given back anyway.</summary>
    internal static readonly TimeSpan AbandonedCallGrace = TimeSpan.FromMinutes(2);

    public async Task<LlmResult> CompleteAsync(LlmCall call, CancellationToken ct)
    {
        // The permit is given back when the model call itself ends, not when the caller stops waiting: an abandoned call
        // (below) is still running at the service, so it still counts towards MaxConcurrentCalls and its tokens still count.
        // The wait for a place is limited by the call's own timeout (then the call itself gets its full timeout).
        IDisposable permit = await Counted(call, () => budget.BeginCallAsync(call.Scope, ct, call.Timeout));
        StrongBox<int> usageRecorded = new();
        // 0 running, 1 abandoned by the caller while still holding its place, 2 place given back.
        StrongBox<int> held = new();

        long started = Stopwatch.GetTimestamp();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(call.Timeout);

        try
        {
            // WaitAsync as well as the token: the SDK does not always honour cancellation (a failing connection was seen to
            // hang for over a minute), and a bot whose call hangs shows "typing" and misses its turns. The abandoned call's
            // error is observed so it is not reported as unobserved.
            Task<LlmResult> pending;
            try
            {
                pending = inner.CompleteAsync(call, limit.Token);
            }
            catch
            {
                permit.Dispose();
                held.Value = 2;
                throw;
            }
            _ = pending.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            // When the call ends, its tokens count and its place is given back. A call that never ends at all must not hold
            // its place for good: past its timeout plus a grace it is let go (and its tokens, if it ever answers, go uncounted).
            _ = pending.WaitAsync(call.Timeout + AbandonedCallGrace).ContinueWith(t =>
            {
                if (pending.IsCompletedSuccessfully) RecordUsageOnce(usageRecorded, pending.Result);
                permit.Dispose();
                if (Interlocked.Exchange(ref held.Value, 2) == 1) budget.ReleaseAbandoned();
                _ = t.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            LlmResult result = await pending.WaitAsync(limit.Token);
            RecordUsageOnce(usageRecorded, result);
            budget.RecordSuccess();

            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            AiMetrics.Calls.Add(1, new KeyValuePair<string, object?>("kind", call.Kind), new KeyValuePair<string, object?>("outcome", "ok"));
            AiMetrics.LatencyMs.Record(ms, new KeyValuePair<string, object?>("kind", call.Kind));
            AiMetrics.Tokens.Add(result.InputTokens, new KeyValuePair<string, object?>("kind", call.Kind), new KeyValuePair<string, object?>("type", "input"));
            AiMetrics.Tokens.Add(result.OutputTokens, new KeyValuePair<string, object?>("kind", call.Kind), new KeyValuePair<string, object?>("type", "output"));

            logger.LogDebug("AI {Kind} call took {Ms:0} ms ({In} in, {Cached} cached, {Out} out, {Reasoning} reasoning)",
                call.Kind, ms, result.InputTokens, result.CachedTokens, result.OutputTokens, result.ReasoningTokens);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The caller gave up (the stage ended). That says nothing about the model.
            Outcome(call, "cancelled");
            throw;
        }
        catch (OperationCanceledException)
        {
            // Unless the call already ended, it keeps its place: a queue that times out behind it then counts as a failure.
            if (Interlocked.CompareExchange(ref held.Value, 1, 0) == 0) budget.MarkAbandoned();
            budget.RecordFailure();
            Outcome(call, "timeout");
            throw new TimeoutException($"The AI {call.Kind} call took longer than {call.Timeout.TotalMilliseconds:0} ms.");
        }
        catch (LlmBlockedException)
        {
            // The model's safety filter said no. That is not an outage, so it does not count towards the breaker.
            Outcome(call, "blocked");
            throw;
        }
        catch (Exception ex)
        {
            budget.RecordFailure();
            Outcome(call, "error");
            // The type, and the message when it is one of ours or the service's error text (things like "MaxOutputTokens ran
            // out" or "HTTP 404: deployment not found"). Neither holds a prompt, a reply or a credential.
            logger.LogWarning("AI {Kind} call failed: {Type} {Reason}", call.Kind, ex.GetType().Name,
                ex is InvalidOperationException or TimeoutException or LlmServiceException ? ex.Message : "");
            throw;
        }
    }

    // The caller's success path and the call's own end both get here; only the first one counts.
    private void RecordUsageOnce(StrongBox<int> recorded, LlmResult result)
    {
        if (Interlocked.Exchange(ref recorded.Value, 1) == 0) budget.RecordUsage((long)result.InputTokens + result.OutputTokens);
    }

    private async Task<T> Counted<T>(LlmCall call, Func<Task<T>> begin)
    {
        try
        {
            return await begin();
        }
        catch (AiUnavailableException)
        {
            Outcome(call, "refused");
            throw;
        }
        catch (TimeoutException)
        {
            // Every place stayed taken for the whole timeout (a failure only when abandoned calls held them).
            Outcome(call, "timeout");
            throw;
        }
    }

    private static void Outcome(LlmCall call, string outcome) =>
        AiMetrics.Calls.Add(1, new KeyValuePair<string, object?>("kind", call.Kind), new KeyValuePair<string, object?>("outcome", outcome));
}
