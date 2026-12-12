using Microsoft.AspNetCore.SignalR;

namespace TuringTown.Hubs;

/// <summary>
/// Limits on every hub call, per connection. <c>GameActionRouter</c> already throttles a seat's game actions, but
/// joins and the lobby calls broadcast to the whole room, so one looping client could flood everyone in it; and the
/// HTTP rate limit on rooms does not cover a join over an open connection, which could otherwise be used to try room
/// codes as fast as the connection allows. The limits are far above what a real phone or TV does.
/// </summary>
public sealed class HubThrottleFilter(TimeProvider time) : IHubFilter
{
    internal const int CallsPerWindow = 120;
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    /// <summary>Joins refused as gone for good (<see cref="JoinRefusals"/>) before the connection is closed.</summary>
    internal const int FailedJoinLimit = 10;

    internal const string SlowDown = "Slow down a little.";
    private const string StateKey = "throttle";

    private sealed class State
    {
        public DateTimeOffset WindowStart;
        public int Calls;
        public int FailedJoins;
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        HubCallerContext context = invocation.Context;
        State state;
        lock (context.Items)
        {
            if (context.Items.TryGetValue(StateKey, out object? held) && held is State s) state = s;
            else context.Items[StateKey] = state = new State { WindowStart = time.GetUtcNow() };
        }

        lock (state)
        {
            DateTimeOffset now = time.GetUtcNow();
            if (now - state.WindowStart >= Window)
            {
                state.WindowStart = now;
                state.Calls = 0;
            }
            if (++state.Calls > CallsPerWindow) throw new HubException(SlowDown);
        }

        try
        {
            return await next(invocation);
        }
        catch (HubException ex) when (JoinRefusals.All.Contains(ex.Message))
        {
            bool tooMany;
            lock (state) tooMany = ++state.FailedJoins >= FailedJoinLimit;
            if (tooMany) context.Abort();
            throw;
        }
    }
}
