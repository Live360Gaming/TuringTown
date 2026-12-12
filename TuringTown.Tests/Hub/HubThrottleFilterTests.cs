using System.Net;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Hubs;

namespace TuringTown.Tests;

/// <summary>The hub's own limits: calls per connection, refused joins per connection and per client address.</summary>
public class HubThrottleFilterTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly FailedJoinLog _log;
    private readonly HubThrottleFilter _filter;

    public HubThrottleFilterTests()
    {
        _log = new FailedJoinLog(_time);
        _filter = new HubThrottleFilter(_time, _log);
    }

    private sealed class StubHub : Hub
    {
        public void SetReady() { }
        public void JoinAsPlayer() { }
    }

    private sealed class StubContext(string? address) : HubCallerContext
    {
        private readonly FeatureCollection _features = MakeFeatures(address);
        public bool Aborted { get; private set; }
        public override string ConnectionId => "c";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;

        private static FeatureCollection MakeFeatures(string? address)
        {
            FeatureCollection features = new();
            if (address is null) return features;
            DefaultHttpContext http = new();
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
            return features;
        }
    }

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private static HubInvocationContext Invocation(HubCallerContext context, string method) =>
        new(context, new EmptyServices(), new StubHub(), typeof(StubHub).GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!, []);

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private ValueTask<object?> Call(HubCallerContext context, string method = nameof(StubHub.SetReady)) =>
        _filter.InvokeMethodAsync(Invocation(context, method), _ => ValueTask.FromResult<object?>(null));

    private ValueTask<object?> RefusedJoin(HubCallerContext context) =>
        _filter.InvokeMethodAsync(Invocation(context, nameof(StubHub.JoinAsPlayer)), _ => throw new HubException(JoinRefusals.RoomNotFound));

    [Fact]
    public async Task A_connection_may_make_so_many_calls_per_window_and_then_again_in_the_next()
    {
        StubContext context = new(null);
        for (int i = 0; i < HubThrottleFilter.CallsPerWindow; i++) await Call(context);

        HubException refused = await Assert.ThrowsAsync<HubException>(() => Call(context).AsTask());
        Assert.Equal(HubThrottleFilter.SlowDown, refused.Message);

        _time.Advance(HubThrottleFilter.Window);
        await Call(context);
    }

    [Fact]
    public async Task Each_connection_has_its_own_window()
    {
        StubContext busy = new(null);
        for (int i = 0; i < HubThrottleFilter.CallsPerWindow; i++) await Call(busy);
        await Assert.ThrowsAsync<HubException>(() => Call(busy).AsTask());

        await Call(new StubContext(null));
    }

    [Fact]
    public async Task A_connection_is_closed_after_too_many_refused_joins()
    {
        StubContext context = new("10.0.0.1");
        for (int i = 0; i < HubThrottleFilter.FailedJoinLimit - 1; i++)
            await Assert.ThrowsAsync<HubException>(() => RefusedJoin(context).AsTask());
        Assert.False(context.Aborted);

        await Assert.ThrowsAsync<HubException>(() => RefusedJoin(context).AsTask());
        Assert.True(context.Aborted);
    }

    [Fact]
    public async Task An_address_with_too_many_refused_joins_is_refused_on_a_new_connection_until_the_window_passes()
    {
        for (int i = 0; i < FailedJoinLog.AddressLimit; i++)
            await Assert.ThrowsAsync<HubException>(() => RefusedJoin(new StubContext("10.0.0.2")).AsTask());

        // A fresh connection from the same address: its join never reaches the hub.
        StubContext next = new("10.0.0.2");
        bool reached = false;
        HubException refused = await Assert.ThrowsAsync<HubException>(() => _filter.InvokeMethodAsync(
            Invocation(next, nameof(StubHub.JoinAsPlayer)), _ =>
            {
                reached = true;
                return ValueTask.FromResult<object?>(null);
            }).AsTask());
        Assert.Equal(HubThrottleFilter.SlowDown, refused.Message);
        Assert.False(reached);
        Assert.True(next.Aborted);

        // Another address, and the same address's other calls, are not affected.
        await Call(new StubContext("10.0.0.3"), nameof(StubHub.JoinAsPlayer));
        await Call(new StubContext("10.0.0.2"));

        _time.Advance(FailedJoinLog.AddressWindow);
        await Call(new StubContext("10.0.0.2"), nameof(StubHub.JoinAsPlayer));
    }

    [Fact]
    public async Task A_party_on_one_address_rejoining_after_a_restart_is_not_blocked()
    {
        // Twenty phones on one Wi-Fi, each refused twice (their saved seats are gone), then joining for real.
        for (int phone = 0; phone < 20; phone++)
        {
            StubContext context = new("192.168.1.1");
            await Assert.ThrowsAsync<HubException>(() => RefusedJoin(context).AsTask());
            await Assert.ThrowsAsync<HubException>(() => RefusedJoin(context).AsTask());
        }

        Assert.False(_log.IsBlocked("192.168.1.1"));
        await Call(new StubContext("192.168.1.1"), nameof(StubHub.JoinAsPlayer));
    }
}
