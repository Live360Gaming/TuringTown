using Microsoft.AspNetCore.SignalR;

namespace TuringTown.Hubs;

/// <summary>
/// Limits on every hub call. <c>GameActionRouter</c> already throttles a seat's game actions, but joins and the lobby
/// calls broadcast to the whole room, so one looping client could flood everyone in it; and the HTTP rate limit on rooms
/// does not cover a join over an open connection, which could otherwise be used to try room codes as fast as the
/// connection allows. Per connection: <see cref="CallsPerWindow"/> calls per <see cref="Window"/>, and the connection is
/// closed after <see cref="FailedJoinLimit"/> refused joins. Per client address (<see cref="FailedJoinLog"/>): an address
/// with too many refused joins is refused every join for a while, even on a new connection. The limits are far above
/// what a real phone or TV does.
/// </summary>
public sealed class HubThrottleFilter(TimeProvider time, FailedJoinLog failedJoins) : IHubFilter
{
    internal const int CallsPerWindow = 120;
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    /// <summary>Joins refused as gone for good (<see cref="JoinRefusals"/>) before the connection is closed.</summary>
    internal const int FailedJoinLimit = 10;

    /// <summary>The refusal for a call over a limit. Not final for the client, so it backs off and tries again later.</summary>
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

        bool join = IsJoin(invocation.HubMethodName);
        string? address = join ? AddressOf(context) : null;
        if (address is not null && failedJoins.IsBlocked(address))
        {
            context.Abort();
            throw new HubException(SlowDown);
        }

        try
        {
            return await next(invocation);
        }
        catch (HubException ex) when (JoinRefusals.All.Contains(ex.Message))
        {
            if (address is not null) failedJoins.Record(address);
            bool tooMany;
            lock (state) tooMany = ++state.FailedJoins >= FailedJoinLimit;
            if (tooMany) context.Abort();
            throw;
        }
    }

    private static bool IsJoin(string method) => method is nameof(GameHub.JoinAsPlayer) or nameof(GameHub.JoinAsHost);

    // The address the forwarded-headers middleware settled on (Program.cs), as the HTTP rate limit uses.
    private static string? AddressOf(HubCallerContext context) => context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
}
