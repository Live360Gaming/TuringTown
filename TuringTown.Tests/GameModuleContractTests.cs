using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The rules every game must keep, run against every game the app registers (see <see cref="GameRegistration.AddGames"/>),
/// on the app's own settings and scripted agents, with a fake clock. A new game gets these tests by being registered.
/// </summary>
public class GameModuleContractTests
{
    /// <summary>Records every broadcast as the JSON SignalR would send.</summary>
    internal sealed class Recorder : IRoomBroadcaster
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

        public List<GameState> States { get; } = [];
        public List<string> Messages { get; } = [];

        public int StateCount
        {
            get
            {
                lock (States) return States.Count;
            }
        }

        private Task Record(object payload)
        {
            lock (Messages) Messages.Add(JsonSerializer.Serialize(payload, Json));
            return Task.CompletedTask;
        }

        public Task StateChanged(Room room, GameState state)
        {
            lock (States) States.Add(state);
            return Record(state);
        }

        public Task RosterChanged(Room room) => Record(room.GetRoster());
        public Task RoomChanged(Room room) => Record(room.GetSnapshot());
        public Task ChatMessage(Room room, ChatMessage message) => Record(message);
        public Task Typing(Room room, Guid playerId, bool typing) => Record(new { playerId, typing });
        public Task Progress(Room room, ProgressInfo progress)
        {
            room.RecordProgress(progress);
            return Record(progress);
        }

        public Task SeatTaken(Room room, string connectionId) => Task.CompletedTask;
        public Task GameError(Room room, string message) => Record(message);

        // Told to one player alone, so never in the broadcasts.
        public Task Secret(Room room, Guid playerId, SecretInfo secret) => Task.CompletedTask;
    }

    /// <summary>The app with a fake clock and a recording broadcaster; one game of <paramref name="gameId"/> in a room.</summary>
    internal sealed class ContractRun : IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;

        public FakeTimeProvider Time { get; } = new();
        public Recorder Broadcasts { get; } = new();
        public Room Room { get; }
        public IGameModule Module { get; }
        public IGameEngine Engine { get; }
        public List<Player> Humans { get; } = [];
        public Task<GameResult> Outcome { get; }

        public ContractRun(string gameId, int humans = 3, IReadOnlyDictionary<string, string>? settings = null)
        {
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                foreach ((string key, string value) in settings ?? new Dictionary<string, string>())
                    b.UseSetting(key, value);
                b.ConfigureServices(s => s
                    .AddSingleton<TimeProvider>(Time)
                    .AddSingleton<IRoomBroadcaster>(Broadcasts));
            });

            GameCatalog catalog = _factory.Services.GetRequiredService<GameCatalog>();
            Module = catalog.Modules.Single(m => m.GameId == gameId);

            Room = new Room(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
            for (int i = 0; i < humans; i++)
            {
                Assert.True(Room.TryAddPlayer(out Player? p, out _));
                Humans.Add(p!);
                Room.SetConnected(p!.Id, $"conn-{i}");
                Assert.Equal(ReadyError.None, Room.TrySetReady(p.Id, true));
            }
            Assert.Equal(RoomStartError.None, Room.TryStart(catalog.BotCountFor));

            NightAi ai = _factory.Services.GetRequiredService<NightAiSelector>().Select();
            Engine = Module.Create(new GameContext(Room, ai, new NightContext()));
            Outcome = Task.Run(Engine.PlayAsync);
        }

        public IReadOnlyList<PlayerSeat> Seats => Room.GetSeats();

        /// <summary>Moves the fake clock in steps until <paramref name="condition"/> holds, letting the game catch up in between.</summary>
        public async Task UntilAsync(Func<bool> condition, string what, Func<Task>? eachStep = null)
        {
            for (int i = 0; i < 3000; i++)
            {
                if (condition()) return;
                if (eachStep is not null) await eachStep();
                Time.Advance(TimeSpan.FromSeconds(2));
                await Task.Delay(1);
            }
            throw new TimeoutException($"{Module.GameId} never reached: {what} (stuck in {Room.State.GameId} {Room.State.Stage} {Room.State.Round}/{Room.State.Step})");
        }

        public async ValueTask DisposeAsync()
        {
            Engine.Cancel();
            await Task.WhenAny(Outcome, Task.Delay(5000));
            Engine.Dispose();
            await _factory.DisposeAsync();
        }
    }

    public static TheoryData<string> Games()
    {
        using WebApplicationFactory<Program> factory = new();
        return new TheoryData<string>(factory.Services.GetRequiredService<GameCatalog>().Modules.Select(m => m.GameId));
    }

    [Fact]
    public void The_app_registers_the_built_in_games_with_their_seat_rules()
    {
        using WebApplicationFactory<Program> factory = new();
        GameCatalog catalog = factory.Services.GetRequiredService<GameCatalog>();

        // Other games may be registered too (a new game adds its own line), so only the built-in ones are named here.
        string[] builtIn = [TuringTownModule.Id, WittyBitsModule.Id, ShoutOutModule.Id];
        Assert.Equal(builtIn, catalog.Modules.Select(m => m.GameId).Where(builtIn.Contains));
        for (int humans = 1; humans <= 12; humans++)
            Assert.True(catalog.BotCountFor(humans) >= TestSeats.BotCountFor(humans), $"{humans} humans");
    }

    [Theory]
    [MemberData(nameof(Games))]
    public void A_game_has_a_planner_blurb_and_a_night_seats_enough_for_it(string gameId)
    {
        using WebApplicationFactory<Program> factory = new();
        GameCatalog catalog = factory.Services.GetRequiredService<GameCatalog>();
        IGameModule module = catalog.Modules.Single(m => m.GameId == gameId);

        PlannableGame info = catalog.InfoFor(module);
        Assert.Equal(gameId, info.GameId);
        Assert.False(string.IsNullOrWhiteSpace(info.Title));
        Assert.False(string.IsNullOrWhiteSpace(info.Description));

        for (int humans = 1; humans <= 12; humans++)
        {
            int bots = catalog.BotCountFor(humans);
            Assert.True(bots >= module.Seats.BotsFor(humans), $"{gameId}: {humans} humans need {module.Seats.BotsFor(humans)} bots, the night seats {bots}");
            Assert.True(humans + bots >= module.Seats.MinSeats, $"{gameId}: {humans} humans and {bots} bots are fewer than {module.Seats.MinSeats} seats");
        }
    }

    [Theory]
    [MemberData(nameof(Games))]
    public async Task A_game_plays_to_the_end_when_nobody_acts_and_a_player_drops_and_never_broadcasts_a_role(string gameId)
    {
        await using ContractRun run = new(gameId);
        Assert.Equal(gameId, run.Engine.GameKey);

        Player dropped = run.Humans[0];
        bool hasDropped = false, continued = false;
        await run.UntilAsync(() => run.Outcome.IsCompleted, "the end of the game", async () =>
        {
            // Past its first stage, a phone goes away: the game must not wait for it.
            if (!hasDropped && run.Broadcasts.StateCount > 1)
            {
                hasDropped = true;
                Assert.True(run.Room.SetDisconnected(dropped.Id, "conn-0"));
                if (run.Engine is IWatchesPresence watcher) await watcher.NotifyPresenceChangedAsync();
            }
            // The host leaves the Results screen as soon as it shows.
            if (run.Engine is IAwaitsContinue { AwaitingContinue: not null } awaiting && awaiting.Continue() is null) continued = true;
        });

        GameResult outcome = await run.Outcome;
        Assert.True(outcome.Completed, $"{gameId} did not complete");
        Assert.True(hasDropped);

        // Every state it sent is its own, and a game that holds a screen for the host to continue from got there. A game
        // without one (no IAwaitsContinue) just ends.
        GameState[] states;
        lock (run.Broadcasts.States) states = run.Broadcasts.States.ToArray();
        Assert.All(states, s => Assert.Equal(gameId, s.GameId));
        Assert.Equal(run.Engine is IAwaitsContinue, continued);

        // Points only for seated players; only bots unmasked.
        HashSet<Guid> seats = run.Seats.Select(s => s.Id).ToHashSet();
        HashSet<Guid> bots = run.Seats.Where(s => s.IsBot).Select(s => s.Id).ToHashSet();
        Assert.All(outcome.SeatPoints().Keys, id => Assert.Contains(id, seats));
        Assert.All(outcome.SeatTags.Keys, id => Assert.Contains(id, seats));
        Assert.All(outcome.Unmasked, id => Assert.Contains(id, bots));
        if (run.Engine is IRevealsSeats reveals) Assert.All(reveals.GetUnmasked(), id => Assert.Contains(id, bots));

        // No broadcast ever carries the role field.
        string[] messages;
        lock (run.Broadcasts.Messages) messages = run.Broadcasts.Messages.ToArray();
        Assert.All(messages, m => Assert.DoesNotContain("\"isBot\"", m, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(Games))]
    public async Task A_paused_game_holds_its_stage_and_moves_on_after_resuming(string gameId)
    {
        await using ContractRun run = new(gameId);
        await run.UntilAsync(() => run.Room.State.GameId == gameId && run.Room.State.EndsAtUtcMs is not null, "a stage with a deadline");
        GameState before = run.Room.State;

        IHasPause pausable = Assert.IsAssignableFrom<IHasPause>(run.Engine);
        Assert.Null(await pausable.SetPausedAsync(true));
        Assert.True(pausable.IsPaused);
        // Far past the deadline: a paused game stays put.
        for (int i = 0; i < 20; i++)
        {
            run.Time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(1);
        }
        Assert.Equal(before.Stage, run.Room.State.Stage);
        Assert.Equal(before.Round, run.Room.State.Round);
        Assert.NotNull(run.Room.State.PausedAtUtcMs);

        Assert.Null(await pausable.SetPausedAsync(false));
        Assert.False(pausable.IsPaused);
        Assert.Null(run.Room.State.PausedAtUtcMs);
        await run.UntilAsync(() => run.Room.State.Stage != before.Stage || run.Room.State.Round != before.Round || run.Room.State.Step != before.Step,
            "the next stage after resuming");
    }

    [Theory]
    [MemberData(nameof(Games))]
    public async Task A_cancelled_game_stops_at_once_and_reports_it_did_not_complete(string gameId)
    {
        await using ContractRun run = new(gameId);
        await run.UntilAsync(() => run.Broadcasts.StateCount > 1, "a second stage");

        run.Engine.Cancel();
        GameResult outcome = await run.Outcome.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(outcome.Completed);
    }
}

/// <summary>The seat rules of the built-in games, the way the app registers them.</summary>
internal static class TestSeats
{
    public static readonly SeatRules[] All = [TuringTownModule.SeatRules, WittyBitsModule.SeatRules, ShoutOutModule.SeatRules];

    public static int BotCountFor(int humans) => GameCatalog.BotCountFor(All, humans);

    public static int SeatsFor(int maxHumans) => GameCatalog.SeatsFor(All, maxHumans);
}
