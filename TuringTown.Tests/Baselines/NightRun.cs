using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// A whole game night started the way the hub starts one (<see cref="GameCoordinator.StartGame"/>), on the app's own
/// registration, settings and scripted agents, with a fake clock and a recording broadcaster. Every game is enabled.
/// Nobody acts: the host just presses on through the tutorial, the results, the scoreboard and the finale.
/// </summary>
internal sealed class NightRun : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public FakeTimeProvider Time { get; } = new();
    public GameModuleContractTests.Recorder Broadcasts { get; } = new();
    public Room Room { get; }
    public Player[] Players { get; }
    public GameCoordinator Coordinator { get; }
    public GameCatalog Catalog { get; }

    /// <param name="games">The games the host picked, in order; empty lets the AI (the scripted planner) pick.</param>
    public NightRun(IReadOnlyList<string> games, bool finalReveal = true, int humans = 3, Func<int, string?>? names = null)
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureServices(s => s
            .AddSingleton<TimeProvider>(Time)
            .AddSingleton<IRoomBroadcaster>(Broadcasts)
            .AddSingleton(GameDefinitions.AllEnabled())));

        Catalog = _factory.Services.GetRequiredService<GameCatalog>();
        Coordinator = _factory.Services.GetRequiredService<GameCoordinator>();
        GameOptions options = _factory.Services.GetRequiredService<IOptions<GameOptions>>().Value;

        Room = TestRooms.ReadyLobby(humans, out Player[] players, options, Catalog.LobbyGames(), names: names);
        Players = players;

        if (games.Count > 0)
            Assert.Equal(RoomSettingsError.None, Room.TryUpdateSettings(null, null, games.ToArray(), finalReveal));
    }

    /// <summary>Every state the room published, in order.</summary>
    public GameState[] States
    {
        get
        {
            lock (Broadcasts.States) return Broadcasts.States.ToArray();
        }
    }

    /// <summary>Starts the night and plays it until the room is back in the lobby.</summary>
    public async Task PlayAsync()
    {
        Assert.Equal(RoomStartError.None, Coordinator.StartGame(Room));
        Assert.True(Coordinator.TryGetNight(Room, out GameNight? night));

        long pressed = 0;
        bool left = false;
        for (int i = 0; i < 20000; i++)
        {
            if (night!.Completion.IsCompleted) break;

            GameState state = Room.State;
            // Back in the lobby: the clock stops here, so lobby timers (the away seats' grace) start from the night's
            // end. Advancing until the night's task completes let a slow machine eat that grace before a test looked.
            if (state.Stage != NightStages.Lobby) left = true;
            else if (left) break;
            if (state.StageSeq != pressed)
            {
                if (state.Stage == CommonStages.Tutorial && Coordinator.TryGetEngine(Room, out IGameEngine? engine) && engine is IHasTutorial tutorial && tutorial.TutorialDone() is null)
                    pressed = state.StageSeq;
                else if (state.Stage is CommonStages.Results or NightStages.Scoreboard or NightStages.Highlights or NightStages.Finale && night.Continue(state.StageSeq) is null)
                    pressed = state.StageSeq;
            }

            Time.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(1);
        }

        await night!.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(NightStages.Lobby, Room.State.Stage);
    }

    public async ValueTask DisposeAsync()
    {
        Coordinator.StopGame(Room);
        await _factory.DisposeAsync();
    }
}
