using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// Rooms nobody is connected to are closed after <see cref="GameOptions.AbandonedRoomMinutes"/>, on the app's own
/// registration and a fake clock; a room with anyone connected is never touched.
/// </summary>
public sealed class RoomSweeperTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RoomManager _rooms;
    private readonly RoomSweeper _sweeper;

    public RoomSweeperTests()
    {
        // The test sweeps by hand: the app's own sweeper (a timer on the same fake clock) would race it.
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<TimeProvider>(_time);
            s.RemoveAll<IHostedService>();
        }));
        _rooms = _factory.Services.GetRequiredService<RoomManager>();
        _sweeper = ActivatorUtilities.CreateInstance<RoomSweeper>(_factory.Services);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<IReadOnlyList<Room>> SweepAfterAsync(TimeSpan wait)
    {
        _time.Advance(wait);
        return await _sweeper.SweepAsync();
    }

    [Fact]
    public async Task A_room_nobody_is_connected_to_is_closed_after_the_limit_and_its_night_stops()
    {
        Room room = _rooms.CreateRoom();
        room.ClaimHost("tv");
        for (int i = 0; i < 2; i++)
        {
            Assert.True(room.TryAddPlayer(out Player? p, out _));
            room.SetConnected(p!.Id, $"conn-{i}");
            Assert.Equal(ReadyError.None, room.TrySetReady(p.Id, true));
        }
        GameCoordinator games = _factory.Services.GetRequiredService<GameCoordinator>();
        Assert.Equal(RoomStartError.None, games.StartGame(room));

        // Everyone goes: the TV's tab is closed and the phones drop.
        room.ReleaseHost("tv");
        foreach (var seat in room.GetSeats().Where(s => !s.IsBot)) room.SetDisconnected(seat.Id, room.ConnectionOf(seat.Id)!);

        Assert.Empty(await SweepAfterAsync(TimeSpan.Zero));
        Assert.Empty(await SweepAfterAsync(TimeSpan.FromMinutes(9)));
        Assert.Equal([room], await SweepAfterAsync(TimeSpan.FromMinutes(2)));
        Assert.False(_rooms.TryGetRoom(room.Code, out _));
        // The night was cancelled; it lets go of the room once its loop has wound down.
        for (int i = 0; i < 100 && games.TryGetNight(room, out _); i++) await Task.Delay(20);
        Assert.False(games.TryGetNight(room, out _));
    }

    [Fact]
    public async Task A_room_with_one_phone_connected_or_a_TV_back_in_time_stays()
    {
        Room phone = _rooms.CreateRoom();
        Assert.True(phone.TryAddPlayer(out Player? p, out _));
        phone.SetConnected(p!.Id, "conn");

        Room tv = _rooms.CreateRoom();
        tv.ClaimHost("tv-1");
        tv.ReleaseHost("tv-1");

        Assert.Empty(await SweepAfterAsync(TimeSpan.Zero));
        Assert.Empty(await SweepAfterAsync(TimeSpan.FromMinutes(9)));
        // The TV comes back (a new connection) before the limit: the clock starts again the next time it is empty.
        tv.ClaimHost("tv-2");
        Assert.Empty(await SweepAfterAsync(TimeSpan.FromMinutes(5)));
        tv.ReleaseHost("tv-2");
        Assert.Empty(await SweepAfterAsync(TimeSpan.FromMinutes(1)));
        Assert.Empty(await SweepAfterAsync(TimeSpan.FromMinutes(9)));
        Assert.Equal([tv], await SweepAfterAsync(TimeSpan.FromMinutes(2)));
        Assert.True(_rooms.TryGetRoom(phone.Code, out _));
    }

    [Fact]
    public void Releasing_one_TV_connection_says_whether_another_is_still_open()
    {
        // The hub resumes a paused game only when the last TV connection is gone.
        Room room = _rooms.CreateRoom();
        room.ClaimHost("tv-old");
        room.ClaimHost("tv-new");
        Assert.True(room.ReleaseHost("tv-old"));
        Assert.False(room.ReleaseHost("tv-new"));
    }

    [Fact]
    public void New_rooms_never_share_a_code()
    {
        Room[] made = Enumerable.Range(0, 200).Select(_ => _rooms.CreateRoom()).ToArray();
        Assert.Equal(made.Length, made.Select(r => r.Code).Distinct().Count());
        Assert.All(made, r => Assert.True(_rooms.TryGetRoom(r.Code, out Room? found) && ReferenceEquals(found, r)));
    }

    [Fact]
    public async Task A_closed_room_never_starts_another_night()
    {
        // The hub keeps the room per connection, so a leader still connected after the TV quit holds a closed room.
        Room room = TestRooms.ReadyLobby(3, out _);
        GameCoordinator games = _factory.Services.GetRequiredService<GameCoordinator>();
        await _factory.Services.GetRequiredService<RoomCloser>().CloseAsync(room, "host");

        Assert.Equal(RoomStartError.Closed, games.StartGame(room));
        Assert.False(games.TryGetNight(room, out _));
        Assert.Equal(NightStages.Lobby, room.State.Stage);
    }
}
