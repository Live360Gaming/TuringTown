using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TuringTown.Hubs;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// Plays whole games against the real app over real SignalR connections, reading the same JSON the browser
/// client receives. This is what guards the contract between the server and game/src/core/session.js.
/// </summary>
public partial class HubIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private sealed class RejectContent : IContentFilter
    {
        public Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct) => Task.FromResult(false);
    }

    /// <summary>
    /// Plays Turing Town first, then Witty Bits, then Shout Out, so a test knows which game comes when; any other game on
    /// offer comes after them (a plan must play every game once).
    /// </summary>
    private sealed class TuringTownFirst : IGameNightPlanner
    {
        private static readonly string[] First = [TuringTownModule.Id, WittyBitsModule.Id, ShoutOutModule.Id];

        public Task<GameNightPlan> PlanAsync(GameNightPlanRequest request, CancellationToken ct)
        {
            string[] offered = request.Games.Select(g => g.GameId).ToArray();
            return Task.FromResult(new GameNightPlan([.. First.Where(offered.Contains), .. offered.Except(First)], "Bring it on."));
        }
    }

    private readonly WebApplicationFactory<Program> _factory;

    public HubIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(s => s.AddSingleton<IGameNightPlanner>(new TuringTownFirst())
            .AddSingleton(GameDefinitions.Only(TuringTownModule.Id, WittyBitsModule.Id, ShoutOutModule.Id))).ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TuringTown:TutorialMaxSeconds"] = "30",
                ["TuringTown:Rounds"] = "2",
                ["TuringTown:WritingSeconds"] = "30",
                ["TuringTown:QuietLineupSeconds"] = "30",
                ["TuringTown:LineupSeconds"] = "30",
                ["TuringTown:FinalLineupSeconds"] = "30",
                // One AI's card in every round, and full points for as long as the test takes.
                ["TuringTown:TwoAiRoundPercent"] = "0",
                ["TuringTown:FullPointsMs"] = "30000",
                ["TuringTown:RevealSeconds"] = "1",
                ["TuringTown:ResultsSeconds"] = "30",
                ["TuringTown:BotAnswerMinDelayMs"] = "0",
                ["TuringTown:BotAnswerMaxDelayMs"] = "0",
                ["TuringTown:BotPickMinDelayMs"] = "0",
                ["TuringTown:BotPickMaxDelayMs"] = "0",
                ["TuringTown:BotMessagesPerRound"] = "0",
                ["TuringTown:ChatMinIntervalMs"] = "0",
                ["GameNight:PlanRevealSeconds"] = "1",
                ["GameNight:ScoreboardSeconds"] = "30",
                ["GameNight:FinaleSeconds"] = "30",
                // Nothing presses Continue on the Highlights, so its real 15 s would be waited out (and sat at the edge of
                // the stage timeout below).
                ["GameNight:HighlightsSeconds"] = "1",
                ["WittyBits:TutorialMaxSeconds"] = "30",
                ["WittyBits:WritingSeconds"] = "30",
                ["WittyBits:LastBitWritingSeconds"] = "30",
                ["WittyBits:MatchupSeconds"] = "30",
                ["WittyBits:MatchupResultSeconds"] = "1",
                ["WittyBits:NarratorExtraSeconds"] = "0",
                ["WittyBits:ResultsSeconds"] = "30",
                ["WittyBits:BotAnswerMinDelayMs"] = "0",
                ["WittyBits:BotAnswerMaxDelayMs"] = "0",
                ["WittyBits:BotVoteMinDelayMs"] = "0",
                ["WittyBits:BotVoteMaxDelayMs"] = "0",
                ["ShoutOut:TutorialMaxSeconds"] = "30",
                ["ShoutOut:CategoriesSeconds"] = "30",
                ["ShoutOut:Questions"] = "2",
                ["ShoutOut:DoubleQuestions"] = "1",
                ["ShoutOut:ReadSeconds"] = "0",
                ["ShoutOut:BuzzSeconds"] = "2",
                ["ShoutOut:RebuzzSeconds"] = "1",
                ["ShoutOut:AnswerSeconds"] = "2",
                ["ShoutOut:RevealSeconds"] = "1",
                ["ShoutOut:ResultsSeconds"] = "30",
                ["ShoutOut:BotCategoryMinDelayMs"] = "0",
                ["ShoutOut:BotCategoryMaxDelayMs"] = "0"
            })));
    }

    /// <summary>
    /// One client of the hub: the host or a player. Records everything the server pushes.
    /// </summary>
    /// <summary>The StageSeq of the last state this client saw: what its Continue button sends.</summary>
    private static long StageSeq(Client client) => client.States.Last().GetProperty("stageSeq").GetInt64();

    private sealed class Client(HubConnection connection) : IAsyncDisposable
    {
        public HubConnection Connection { get; } = connection;
        public ConcurrentQueue<JsonElement> States { get; } = new();
        public ConcurrentQueue<JsonElement> Chat { get; } = new();
        public ConcurrentQueue<JsonElement> Rosters { get; } = new();
        public ConcurrentQueue<JsonElement> Rooms { get; } = new();
        public ConcurrentQueue<string?> Closed { get; } = new();
        public ConcurrentQueue<string> Errors { get; } = new();
        public ConcurrentQueue<JsonElement> Progress { get; } = new();
        public ConcurrentQueue<JsonElement> Secrets { get; } = new();
        public ConcurrentQueue<JsonElement> Yours { get; } = new();
        public int SeatTaken;
        public JsonElement Joined { get; set; }

        /// <summary>
        /// A game action through Act, named after the hub method that sent it before Act (a short label for tests), for the
        /// game and stage entry this client last saw. A refusal throws a HubException with the refusal's message.
        /// </summary>
        public Task GameAsync(string method) => GameCoreAsync(method, []);

        /// <inheritdoc cref="GameAsync(string)"/>
        public Task GameAsync(string method, object? arg) => GameCoreAsync(method, [arg]);

        /// <inheritdoc cref="GameAsync(string)"/>
        public Task GameAsync(string method, object? arg, object? arg2) => GameCoreAsync(method, [arg, arg2]);

        // Not params: an argument that is itself an array (the voted categories) must stay one argument.
        private async Task GameCoreAsync(string method, object?[] args)
        {
            (string action, object payload) = method switch
            {
                "SubmitTownAnswer" => ("answer", (object)new { text = args[0] }),
                "PickCard" => ("lock", new { cardIds = new[] { args[0] } }),
                "SendChat" => ("chat.send", new { text = args[0] }),
                "SetTyping" => ("chat.typing", new { typing = args[0] }),
                "SubmitWittyAnswer" => ("answer", new { promptId = args[0], text = args[1] }),
                "CastWittyVote" => ("vote", new { answerId = args[0] }),
                "ShoutOutCategories" => ("categories", new { categoryIds = args[0] }),
                "Buzz" => ("buzz", new { }),
                "ShoutOutAnswer" => ("answer", new { optionId = args[0] }),
                _ => throw new ArgumentException($"No action for {method}.", nameof(method))
            };

            JsonElement state = States.Count > 0 ? States.Last() : Joined.GetProperty("state");
            ActRequest request = new(state.GetProperty("gameId").GetString()!, state.GetProperty("stageSeq").GetInt64(), action,
                JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web));
            JsonElement result = await Connection.InvokeAsync<JsonElement>("Act", request);
            if (method != "SetTyping" && !result.GetProperty("ok").GetBoolean()) throw new HubException(result.GetProperty("message").GetString());
        }

        public async Task<JsonElement> WaitForStageAsync(string stage, int? round = null, string? gameId = null)
        {
            for (int i = 0; i < 600; i++)
            {
                foreach (JsonElement state in States)
                    if (state.GetProperty("stage").GetString() == stage && (round is null || state.GetProperty("round").GetInt32() == round)
                        && (gameId is null || state.GetProperty("gameId").GetString() == gameId))
                        return state;
                await Task.Delay(25);
            }
            throw new TimeoutException($"Never saw stage {stage}. Saw: {string.Join(", ", States.Select(s => s.GetProperty("stage").GetString() + s.GetProperty("round").GetInt32()))}");
        }

        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }

    [Fact]
    public async Task A_connection_that_keeps_trying_room_codes_is_closed()
    {
        HubConnection connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "/hubs/game"), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await connection.StartAsync();

        for (int i = 0; i < HubThrottleFilter.FailedJoinLimit; i++)
        {
            string code = RoomCode.CreateRandomRoomCode().ToString();
            await Assert.ThrowsAnyAsync<Exception>(() => connection.InvokeAsync<JsonElement>("JoinAsPlayer", code, Guid.NewGuid(), "no-token"));
        }

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(10))));
        await connection.DisposeAsync();
    }

    private async Task<Client> ConnectAsync(Func<HubConnection, Task<JsonElement>> join, WebApplicationFactory<Program>? factory = null)
    {
        factory ??= _factory;
        HubConnection connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/game"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();

        Client client = new(connection);
        connection.On<JsonElement>("StateChanged", s => client.States.Enqueue(s.Clone()));
        connection.On<JsonElement>("ChatMessage", m => client.Chat.Enqueue(m.Clone()));
        connection.On<JsonElement>("RosterChanged", r => client.Rosters.Enqueue(r.Clone()));
        connection.On<JsonElement>("RoomChanged", r => client.Rooms.Enqueue(r.Clone()));
        connection.On<string?>("RoomClosed", reason => client.Closed.Enqueue(reason));
        connection.On<string>("GameError", message => client.Errors.Enqueue(message));
        connection.On<JsonElement>("Progress", p => client.Progress.Enqueue(p.Clone()));
        connection.On<JsonElement>("Secret", s => client.Secrets.Enqueue(s.Clone()));
        connection.On<JsonElement>("YourTurn", y => client.Yours.Enqueue(y.Clone()));
        connection.On("SeatTaken", () => Interlocked.Increment(ref client.SeatTaken));

        await connection.StartAsync();
        client.Joined = await join(connection);
        return client;
    }

    private record Joined(string RoomCode, Guid PlayerId, string PlayerToken, string CharacterId, string Alias, string Color);

    [Fact]
    public async Task Only_the_TV_can_close_the_room()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;

        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client leader = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await using Client other = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken));

        // A player, even the leader, cannot close the room: quitting only leaves it.
        await Assert.ThrowsAnyAsync<HubException>(() => other.Connection.InvokeAsync("CloseRoom"));
        await Assert.ThrowsAnyAsync<HubException>(() => leader.Connection.InvokeAsync("CloseRoom"));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync($"/api/room/{code}")).StatusCode);

        await host.Connection.InvokeAsync("CloseRoom");

        await WaitUntilAsync(() => !leader.Closed.IsEmpty && !other.Closed.IsEmpty);
        Assert.Equal("host", Assert.Single(leader.Closed));
        Assert.Equal("host", Assert.Single(other.Closed));
        Assert.Empty(host.Closed); // the one who quit is not told
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync($"/api/room/{code}")).StatusCode);
    }

    [Fact]
    public async Task Leaving_frees_the_seat_at_once_and_the_next_player_leads()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client leader = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await using Client other = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken));

        // The join result carries the lobby's settings, so no screen has to poll for them.
        Assert.Equal(2, other.Joined.GetProperty("room").GetProperty("playerCount").GetInt32());
        Assert.True(other.Joined.GetProperty("room").GetProperty("minPlayers").GetInt32() >= 1);

        await leader.Connection.InvokeAsync("LeaveRoom");

        // The room stays open, the seat is gone straight away, and the other player now leads.
        await WaitUntilAsync(() => other.Rosters.Any(r => r.GetArrayLength() == 1));
        // The lobby roster is anonymous: a seat is known by its lobby key, which only its own player is told.
        JsonElement me = Assert.Single(other.Rosters.Last(r => r.GetArrayLength() == 1).EnumerateArray());
        Assert.Equal(other.Joined.GetProperty("youKey").GetGuid(), me.GetProperty("id").GetGuid());
        Assert.Equal("", me.GetProperty("alias").GetString());
        Assert.True(me.GetProperty("leader").GetBoolean());
        await WaitUntilAsync(() => host.Rooms.Any(r => r.GetProperty("playerCount").GetInt32() == 1));
        Assert.Empty(host.Closed);
        Assert.Empty(other.Closed);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync($"/api/room/{code}")).StatusCode);

        // The old seat's credentials no longer work.
        await Assert.ThrowsAnyAsync<HubException>(() => ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken)));
    }

    [Fact]
    public async Task A_settings_change_is_pushed_to_every_screen()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        JsonElement j = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client player = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, j.GetProperty("playerId").GetGuid(), j.GetProperty("playerToken").GetString()));

        using HttpRequestMessage put = new(HttpMethod.Put, $"/api/room/{code}/settings") { Content = JsonContent.Create(new { familyFriendly = false }) };
        put.Headers.Add("X-Host-Token", hostToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(put)).StatusCode);

        await WaitUntilAsync(() => player.Rooms.Any(r => !r.GetProperty("settings").GetProperty("familyFriendly").GetBoolean()));
        await WaitUntilAsync(() => host.Rooms.Any(r => !r.GetProperty("settings").GetProperty("familyFriendly").GetBoolean()));
    }

    [Fact]
    public async Task Only_the_saboteur_is_told_and_a_refreshed_phone_is_told_again()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;

        using (HttpRequestMessage put = new(HttpMethod.Put, $"/api/room/{code}/settings") { Content = JsonContent.Create(new { saboteur = "On" }) })
        {
            put.Headers.Add("X-Host-Token", hostToken);
            Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(put)).StatusCode);
        }

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        List<(Guid Id, string Token, Client Client)> players = [];
        for (int i = 0; i < 4; i++)
        {
            JsonElement j = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            (Guid id, string token) = (j.GetProperty("playerId").GetGuid(), j.GetProperty("playerToken").GetString()!);
            Client client = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, id, token));
            await client.Connection.InvokeAsync("SetReady", true);
            players.Add((id, token, client));
        }

        try
        {
            await host.Connection.InvokeAsync("StartGame");
            await WaitUntilAsync(() => players.Any(p => p.Client.Secrets.Any(s => s.GetProperty("kind").GetString() == "saboteur")));

            (Guid id, string token, Client _) = Assert.Single(players, p => p.Client.Secrets.Any(s => s.GetProperty("kind").GetString() == "saboteur"));
            Assert.Empty(host.Secrets);

            // A refreshed phone: the join result carries the night's secret to the Saboteur alone, between games too.
            await using Client again = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, id, token));
            JsonElement secret = again.Joined.GetProperty("secret");
            Assert.Equal(("saboteur", "game-night"), (secret.GetProperty("kind").GetString(), secret.GetProperty("gameId").GetString()));

            (Guid otherId, string otherToken, Client _) = players.First(p => p.Id != id);
            await using Client other = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, otherId, otherToken));
            Assert.NotEqual("saboteur", other.Joined.TryGetProperty("secret", out JsonElement s) && s.ValueKind == JsonValueKind.Object
                ? s.GetProperty("kind").GetString() : null);
        }
        finally
        {
            await host.Connection.InvokeAsync("CloseRoom");
            foreach ((Guid _, string _, Client client) in players) await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Rejected_questions_notify_the_room_and_the_night_moves_on()
    {
        await using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IContentFilter>(new RejectContent())));
        HttpClient http = factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string token = room.GetProperty("hostToken").GetString()!;
        JsonElement p1Join = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
        JsonElement p2Join = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, token), factory);
        await using Client p1 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, p1Join.GetProperty("playerId").GetGuid(), p1Join.GetProperty("playerToken").GetString()), factory);
        await using Client p2 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, p2Join.GetProperty("playerId").GetGuid(), p2Join.GetProperty("playerToken").GetString()), factory);
        await p1.Connection.InvokeAsync("SetReady", true);
        await p2.Connection.InvokeAsync("SetReady", true);
        await host.Connection.InvokeAsync("StartGame");
        await p1.WaitForStageAsync("Tutorial");
        await host.Connection.InvokeAsync("TutorialDone");
        // Every game is refused its content, so the first one is skipped: the night goes on to its next screen.
        await WaitUntilAsync(() => p1.States.Any(s => s.GetProperty("stage").GetString() is "Scoreboard" or "Finale"));
        await WaitUntilAsync(() => !host.Errors.IsEmpty && !p1.Errors.IsEmpty && !p2.Errors.IsEmpty);
        Assert.Equal(host.Errors.First(), p1.Errors.First());
        Assert.Equal(host.Errors.First(), p2.Errors.First());
        Assert.DoesNotContain(p1.States, s => s.GetProperty("stage").GetString() == "Writing");
        await host.Connection.InvokeAsync("CloseRoom");
    }

    /// <summary>Breaks the set-up of a night (StartGame makes the night's logger) and nothing else.</summary>
    private sealed class NoNightLoggers : Microsoft.Extensions.Logging.ILoggerFactory
    {
        private readonly Microsoft.Extensions.Logging.LoggerFactory _inner = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(GameNight).FullName ? throw new InvalidOperationException("broken setup") : _inner.CreateLogger(categoryName);

        public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider) => _inner.AddProvider(provider);

        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public async Task A_night_that_cannot_be_set_up_puts_the_room_back_in_the_lobby()
    {
        await using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(new NoNightLoggers())));
        HttpClient http = factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string token = room.GetProperty("hostToken").GetString()!;
        JsonElement p1Join = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
        JsonElement p2Join = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, token), factory);
        await using Client p1 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, p1Join.GetProperty("playerId").GetGuid(), p1Join.GetProperty("playerToken").GetString()), factory);
        await using Client p2 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, p2Join.GetProperty("playerId").GetGuid(), p2Join.GetProperty("playerToken").GetString()), factory);
        await p1.Connection.InvokeAsync("SetReady", true);
        await p2.Connection.InvokeAsync("SetReady", true);

        HubException refused = await Assert.ThrowsAsync<HubException>(() => host.Connection.InvokeAsync("StartGame"));
        Assert.Contains("Could not start the game", refused.Message);

        // The room is in the lobby with only the two humans, so it can start again once the problem is gone.
        TuringTown.Services.RoomManager rooms = factory.Services.GetRequiredService<TuringTown.Services.RoomManager>();
        Assert.True(RoomCode.TryFromString(code, out RoomCode roomCode));
        Assert.True(rooms.TryGetRoom(roomCode, out Room? r));
        Assert.Equal(NightStages.Lobby, r!.State.Stage);
        Assert.Equal(2, r.GetSeats().Count);
        await host.Connection.InvokeAsync("CloseRoom");
    }

    [Fact]
    public async Task A_phone_that_comes_back_on_a_new_connection_gets_its_seat_its_stage_and_what_it_already_did()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client p1 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await using Client p2 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken));

        // In the lobby the roster is anonymous: no names, faces or game ids, only the joining player's own seat key.
        JsonElement lobby = p2.Joined.GetProperty("roster");
        Assert.All(lobby.EnumerateArray(), seat => Assert.Equal("", seat.GetProperty("alias").GetString()));
        Assert.DoesNotContain(lobby.EnumerateArray(), seat => seat.GetProperty("id").GetGuid() == joined[0].PlayerId || seat.GetProperty("id").GetGuid() == joined[1].PlayerId);
        Assert.Contains(lobby.EnumerateArray(), seat => seat.GetProperty("id").GetGuid() == p2.Joined.GetProperty("youKey").GetGuid());
        Assert.Equal(joined[1].Alias, p2.Joined.GetProperty("you").GetProperty("alias").GetString());

        await p1.Connection.InvokeAsync("SetReady", true);
        await p2.Connection.InvokeAsync("SetReady", true);
        await host.Connection.InvokeAsync("StartGame");
        await p1.WaitForStageAsync("Tutorial", gameId: "turing-town");
        await host.Connection.InvokeAsync("TutorialDone");
        JsonElement writing = await p1.WaitForStageAsync("Writing");
        await p1.GameAsync("SubmitTownAnswer", "I like pasta");
        await WaitUntilAsync(() => p2.Progress.Any(p => p.GetProperty("done").GetInt32() == 3)); // the bots join in once half the room has

        // In a game every seat is ready (bots too), so the flag says nothing about who is who.
        await WaitUntilAsync(() => !p2.Rosters.IsEmpty && p2.Rosters.Last().GetArrayLength() == 4);
        Assert.All(p2.Rosters.Last().EnumerateArray(), seat => Assert.True(seat.GetProperty("ready").GetBoolean()));

        // The phone comes back on a new connection (a refresh, or a reconnect after the old one was lost).
        await using Client again = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        JsonElement result = again.Joined;
        Assert.Equal("Writing", result.GetProperty("state").GetProperty("stage").GetString());
        Assert.Equal(joined[0].Alias, result.GetProperty("you").GetProperty("alias").GetString());
        // It already answered, so it shows its answer, and the progress counts every seat (bots too).
        Assert.True(result.GetProperty("yours").GetProperty("submitted").GetBoolean());
        Assert.Equal("I like pasta", result.GetProperty("yours").GetProperty("answers")[0].GetString());
        Assert.Equal(result.GetProperty("state").GetProperty("stageSeq").GetInt64(), result.GetProperty("yours").GetProperty("stageSeq").GetInt64());
        JsonElement progress = result.GetProperty("progress");
        Assert.Equal(4, progress.GetProperty("total").GetInt32());
        Assert.Equal(3, progress.GetProperty("done").GetInt32()); // the two bots and this player

        // The old connection is told, and can no longer act for the seat.
        await WaitUntilAsync(() => p1.SeatTaken == 1);
        HubException refused = await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("SubmitTownAnswer", "again"));
        Assert.Contains("another screen", refused.Message);
        // Through Act the refusal is a result with its own code, not an error.
        JsonElement taken = await p1.Connection.InvokeAsync<JsonElement>("Act", new ActRequest("turing-town",
            writing.GetProperty("stageSeq").GetInt64(), "answer", JsonSerializer.SerializeToElement(new { text = "again" })));
        Assert.False(taken.GetProperty("ok").GetBoolean());
        Assert.Equal("SeatTaken", taken.GetProperty("code").GetString());
        Assert.Contains("another screen", taken.GetProperty("message").GetString());

        // A connection that never joined the room cannot act at all.
        await using Client stranger = await ConnectAsync(_ => Task.FromResult(default(JsonElement)));
        HubException notJoined = await Assert.ThrowsAnyAsync<HubException>(() => stranger.Connection.InvokeAsync<JsonElement>("Act",
            new ActRequest("turing-town", 1, "answer", JsonSerializer.SerializeToElement(new { }))));
        Assert.Contains("Join the room first", notJoined.Message);

        // Answering again from the new connection is not counted twice.
        await again.GameAsync("SubmitTownAnswer", "I like tacos");
        await WaitUntilAsync(() => again.Progress.Any());
        Assert.All(again.Progress, p => Assert.True(p.GetProperty("done").GetInt32() <= 3));

        // Every Progress message names the stage it counts.
        Assert.All(p2.Progress, p => Assert.True(p.GetProperty("stageSeq").GetInt64() > 0));
    }

    [Fact]
    public async Task A_phone_refreshed_in_the_lineup_or_the_reveal_gets_its_own_card_and_its_pick_back_and_nobody_elses()
    {
        // A Reveal long enough to refresh in.
        WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["TuringTown:RevealSeconds"] = "60" })));
        HttpClient http = factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        Task<Client> HostAsync() => ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken), factory);
        Task<Client> PlayerAsync(int i) => ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[i].PlayerId, joined[i].PlayerToken), factory);

        await using Client host = await HostAsync();
        await using Client p1 = await PlayerAsync(0);
        await using Client p2 = await PlayerAsync(1);
        await p1.Connection.InvokeAsync("SetReady", true);
        await p2.Connection.InvokeAsync("SetReady", true);
        await host.Connection.InvokeAsync("StartGame");
        await p1.WaitForStageAsync("Tutorial", gameId: "turing-town");
        await host.Connection.InvokeAsync("TutorialDone");
        await p1.WaitForStageAsync("Writing", 1);
        await p2.WaitForStageAsync("Writing", 1);
        await p1.GameAsync("SubmitTownAnswer", "purple waffles");
        await p2.GameAsync("SubmitTownAnswer", "grumpy toast");
        JsonElement lineup = await p1.WaitForStageAsync("Lineup", 1);
        await p2.WaitForStageAsync("Lineup", 1);
        string own1 = await OwnCardAsync(p1, lineup, "purple waffles"), own2 = await OwnCardAsync(p2, lineup, "grumpy toast");
        await p1.GameAsync("PickCard", own2);

        // One of them has picked and the other has not; each gets back what is theirs.
        await using Client lineup1 = await PlayerAsync(0);
        await using Client lineup2 = await PlayerAsync(1);
        AssertBack(lineup1, "Lineup", own1, own2);
        AssertBack(lineup2, "Lineup", own2, null);

        // The refreshed phone plays on.
        await lineup2.GameAsync("PickCard", own1);
        await host.WaitForStageAsync("Reveal", 1);
        await using Client reveal1 = await PlayerAsync(0);
        await using Client reveal2 = await PlayerAsync(1);
        AssertBack(reveal1, "Reveal", own1, own2);
        AssertBack(reveal2, "Reveal", own2, own1);
        // Each fell for the other's card: no points, and a shared first place.
        Assert.All([reveal1, reveal2], c =>
        {
            Assert.Equal(0, c.Joined.GetProperty("yours").GetProperty("total").GetInt32());
            Assert.Equal(1, c.Joined.GetProperty("yours").GetProperty("place").GetInt32());
        });

        // The TV is never told whose card is whose, not even when it comes back.
        await using Client hostAgain = await HostAsync();
        Assert.Equal("Reveal", hostAgain.Joined.GetProperty("state").GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, hostAgain.Joined.GetProperty("yours").ValueKind);
        Assert.Empty(host.Yours);
        Assert.Empty(hostAgain.Yours);
        // And no phone was ever told the other's.
        AssertOnlyTold(own1, p1, lineup1, reveal1);
        AssertOnlyTold(own2, p2, lineup2, reveal2);
        await hostAgain.Connection.InvokeAsync("CloseRoom");

        void AssertBack(Client client, string stage, string own, string? pick)
        {
            JsonElement state = client.Joined.GetProperty("state"), yours = client.Joined.GetProperty("yours");
            Assert.Equal(stage, state.GetProperty("stage").GetString());
            Assert.Equal(state.GetProperty("stageSeq").GetInt64(), yours.GetProperty("stageSeq").GetInt64());
            Assert.Equal([own], yours.GetProperty("answers").EnumerateArray().Select(a => a.GetString()));
            Assert.Equal(pick is null ? [] : [pick], yours.GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(pick is not null, yours.GetProperty("submitted").GetBoolean());
            // The state everyone gets names nobody.
            Assert.All(joined, j =>
            {
                Assert.DoesNotContain(j.PlayerId.ToString(), state.GetRawText());
                Assert.DoesNotContain(j.Alias, state.GetRawText());
            });
        }

        static void AssertOnlyTold(string own, params Client[] clients) =>
            Assert.All(clients.SelectMany(c => c.Yours), y => Assert.Equal([own], y.GetProperty("answers").EnumerateArray().Select(a => a.GetString())));
    }

    [Fact]
    public async Task A_whole_game_runs_over_real_connections()
    {
        HttpClient http = _factory.CreateClient();

        // --- the host creates a room, two players join over HTTP
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;

        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        // Random "Color Fruit" alias, a character key, and a hex colour, as the client expects.
        Assert.All(joined, j =>
        {
            Assert.Matches(@"^[A-Z][a-z]+ [A-Z][a-z]+$", j.Alias);
            Assert.Contains(j.CharacterId, Characters.All);
            Assert.Matches("^#[0-9a-f]{6}$", j.Color);
        });
        Assert.NotEqual(joined[0].Alias, joined[1].Alias);

        // --- everyone connects to the hub
        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client p1 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await using Client p2 = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken));

        // The join result has what a screen needs to render straight away.
        Assert.Equal("Lobby", p1.Joined.GetProperty("state").GetProperty("stage").GetString());
        Assert.Equal("game-night", p1.Joined.GetProperty("state").GetProperty("gameId").GetString());
        Assert.Equal(joined[0].Alias, p1.Joined.GetProperty("you").GetProperty("alias").GetString());
        Assert.True(p1.Joined.GetProperty("serverTimeUtcMs").GetInt64() > 0);
        Assert.Equal(JsonValueKind.Null, host.Joined.GetProperty("you").ValueKind);

        // Wrong credentials are refused.
        await Assert.ThrowsAnyAsync<HubException>(() => ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, "wrong")));
        await Assert.ThrowsAnyAsync<HubException>(() => ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, "wrong")));

        // A connection keeps one seat: joining again as itself is a harmless retry, as anyone else is refused.
        await p2.Connection.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken);
        HubException twice = await Assert.ThrowsAsync<HubException>(() => p2.Connection.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        Assert.Contains("already joined", twice.Message);

        // Only the host or the first player (the leader) can start the game, and players cannot act before it begins.
        await Assert.ThrowsAnyAsync<HubException>(() => p2.Connection.InvokeAsync("StartGame"));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("SendChat", "hi"));

        // Nobody is ready yet, so even the host and the leader cannot start.
        await Assert.ThrowsAnyAsync<HubException>(() => host.Connection.InvokeAsync("StartGame"));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.Connection.InvokeAsync("StartGame"));

        await p1.Connection.InvokeAsync("SetReady", true);
        await p2.Connection.InvokeAsync("SetReady", true);
        await WaitUntilAsync(() => host.Rosters.Count > 0 && host.Rosters.Last().EnumerateArray().All(p => p.GetProperty("ready").GetBoolean()));
        Assert.Single(host.Rosters.Last().EnumerateArray(), p => p.GetProperty("leader").GetBoolean());

        // --- start: the AI plans the night, then the first game's Tutorial, with bots now seated that nobody can tell apart
        await host.Connection.InvokeAsync("StartGame");
        await WaitUntilAsync(() => p1.States.Any(s => s.GetProperty("stage").GetString() == "Planning"
                                                      && s.GetProperty("data").GetProperty("order").GetArrayLength() > 0));
        JsonElement planning = p1.States.Last(s => s.GetProperty("stage").GetString() == "Planning");
        Assert.Equal("game-night", planning.GetProperty("gameId").GetString());
        Assert.Contains("turing-town", planning.GetProperty("data").GetProperty("order").EnumerateArray().Select(g => g.GetProperty("gameId").GetString()));

        JsonElement tutorial = await p1.WaitForStageAsync("Tutorial");
        Assert.Equal("turing-town", tutorial.GetProperty("gameId").GetString());
        Assert.Equal(JsonValueKind.Null, tutorial.GetProperty("data").ValueKind);

        await host.Connection.InvokeAsync("TutorialStep", 2);
        await WaitUntilAsync(() => p2.States.Any(s => s.GetProperty("stage").GetString() == "Tutorial" && s.GetProperty("step").GetInt32() == 2));

        JsonElement roster = p1.Rosters.Last();
        // Two humans get two bots, so the night always has at least four players.
        Assert.Equal(4, roster.GetArrayLength());
        foreach (JsonElement player in roster.EnumerateArray())
            Assert.Equal(["alias", "alive", "characterId", "color", "connected", "id", "leader", "ready"], player.EnumerateObject().Select(p => p.Name).Order().ToArray());

        // --- the leader skips the hook from their phone (nobody else can), and the first prompt arrives in the state
        await Assert.ThrowsAnyAsync<HubException>(() => p2.Connection.InvokeAsync("TutorialDone"));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.Connection.InvokeAsync("TutorialStep", 1));
        await p1.Connection.InvokeAsync("TutorialDone");
        JsonElement writing = await p1.WaitForStageAsync("Writing", 1);
        Assert.False(string.IsNullOrWhiteSpace(writing.GetProperty("data").GetProperty("prompt").GetString()));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("SubmitTownAnswer", "mail me at me@example.com"));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("PickCard", "1"));
        await p1.GameAsync("SubmitTownAnswer", "purple waffles");
        await p2.GameAsync("SubmitTownAnswer", "grumpy toast");

        // --- the lineup: three cards with no names (of the two bots one writes each round), each phone told its own alone, and no chat in the first round
        JsonElement lineup = await p1.WaitForStageAsync("Lineup", 1);
        Assert.Equal(["1", "2", "3"], lineup.GetProperty("data").GetProperty("cards").EnumerateArray().Select(c => c.GetProperty("id").GetString()!));
        Assert.All(lineup.GetProperty("data").GetProperty("cards").EnumerateArray(), c => Assert.Equal(["id", "text"], c.EnumerateObject().Select(x => x.Name).Order()));
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("SendChat", "too early"));
        string own1 = await OwnCardAsync(p1, lineup, "purple waffles"), own2 = await OwnCardAsync(p2, lineup, "grumpy toast");
        Assert.Empty(host.Yours);
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("PickCard", own1));
        await p1.GameAsync("PickCard", own2);
        await p2.GameAsync("PickCard", own1);

        // The reveal says which cards were an AI's, and names nobody.
        JsonElement reveal = await p1.WaitForStageAsync("Reveal", 1);
        Assert.Single(reveal.GetProperty("data").GetProperty("cards").EnumerateArray(), c => c.GetProperty("wasAi").GetBoolean());
        Assert.DoesNotContain(joined[0].PlayerId.ToString(), reveal.GetRawText());
        Assert.DoesNotContain(joined[0].Alias, reveal.GetRawText());

        // --- the second round has a chat: it shows aliases, and a name leak is refused
        await p1.WaitForStageAsync("Writing", 2);
        await p2.WaitForStageAsync("Writing", 2);
        await p1.GameAsync("SubmitTownAnswer", "cold pizza");
        await p2.GameAsync("SubmitTownAnswer", "warm soda");
        lineup = await p1.WaitForStageAsync("Lineup", 2);
        await p2.WaitForStageAsync("Lineup", 2);
        await Assert.ThrowsAnyAsync<HubException>(() => p1.GameAsync("SendChat", "my name is Sam"));
        await p1.GameAsync("SendChat", "hello everyone");

        await WaitUntilAsync(() => host.Chat.Count == 1 && p2.Chat.Count == 1);
        JsonElement line = host.Chat.Single();
        Assert.Equal(joined[0].Alias, line.GetProperty("alias").GetString());
        Assert.Equal("hello everyone", line.GetProperty("text").GetString());
        Assert.Equal(joined[0].CharacterId, line.GetProperty("characterId").GetString());
        Assert.Equal(0, line.GetProperty("mentions").GetArrayLength());

        // An @mention arrives as the ids of the players it names.
        await p2.GameAsync("SendChat", $"@{joined[0].Alias} hi back");
        await WaitUntilAsync(() => host.Chat.Count == 2 && p1.Chat.Count == 2);
        JsonElement reply = host.Chat.Last();
        Assert.Equal(joined[1].Alias, reply.GetProperty("alias").GetString());
        Assert.Equal([joined[0].PlayerId], reply.GetProperty("mentions").EnumerateArray().Select(m => m.GetGuid()).ToArray());

        // --- the last round decides the game
        own1 = await OwnCardAsync(p1, lineup, "cold pizza");
        own2 = await OwnCardAsync(p2, lineup, "warm soda");
        string aiCard = new[] { "1", "2", "3" }.First(id => id != own1 && id != own2);
        await p1.GameAsync("PickCard", aiCard);
        await p2.GameAsync("PickCard", aiCard);
        JsonElement results = await p1.WaitForStageAsync("Results");

        // --- results are the first place roles appear: two bots among four seats
        string? winner = results.GetProperty("data").GetProperty("winner").GetString();
        Assert.Equal("Humans", winner);
        Assert.Equal(2, results.GetProperty("data").GetProperty("rounds").GetArrayLength());
        JsonElement roles = results.GetProperty("data").GetProperty("roles");
        Assert.Equal(4, roles.GetArrayLength());
        Assert.Equal(2, roles.EnumerateArray().Count(r => r.GetProperty("wasBot").GetBoolean()));

        // --- only the host or the leader moves the night on: to the scoreboard. Every bot was unmasked at the
        // results, so the team totals are public, and the winning side has the bonus.
        await Assert.ThrowsAnyAsync<HubException>(() => p2.Connection.InvokeAsync("ContinueNight", StageSeq(p1)));
        await host.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        JsonElement board = await p1.WaitForStageAsync("Scoreboard");
        JsonElement boardTeams = board.GetProperty("data").GetProperty("teams");
        // Round 1 (500): both missed the AI, which earns 0.6 of it. Round 2 (750): both found it, plus the bonus.
        Assert.Equal(1000 + 750, boardTeams.GetProperty("humans").GetInt32());
        Assert.Equal(300, boardTeams.GetProperty("ai").GetInt32());
        Assert.Equal("witty-bits", board.GetProperty("data").GetProperty("next").GetProperty("gameId").GetString());

        // --- Witty Bits on the same seats: everyone is back in, and players write and vote over the hub
        await p1.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        await p1.WaitForStageAsync("Tutorial", gameId: "witty-bits");
        await WaitUntilAsync(() => p1.Rosters.Last().EnumerateArray().All(p => p.GetProperty("alive").GetBoolean()));
        await p1.Connection.InvokeAsync("TutorialDone");
        await PlayWittyBitsAsync([(p1, joined[0].PlayerId), (p2, joined[1].PlayerId)]);

        JsonElement wittyResults = await p1.WaitForStageAsync("Results", gameId: "witty-bits");
        Assert.Equal(4, wittyResults.GetProperty("data").GetProperty("standings").GetArrayLength());

        // --- Shout Out: vote for categories, then buzz in and answer
        await host.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        await WaitUntilAsync(() => p1.States.Last().GetProperty("stage").GetString() == "Scoreboard");
        await p1.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        await p1.WaitForStageAsync("Tutorial", gameId: "shout-out");
        await p1.Connection.InvokeAsync("TutorialDone");
        await PlayShoutOutAsync([(p1, joined[0].PlayerId), (p2, joined[1].PlayerId)]);

        JsonElement shoutResults = await p1.WaitForStageAsync("Results", gameId: "shout-out");
        Assert.Equal(4, shoutResults.GetProperty("data").GetProperty("standings").GetArrayLength());
        Assert.Contains(p1.States, st => st.GetProperty("stage").GetString() == "AnswerReveal");

        // --- the finale: the totals decide the winner, and every role is shown
        await host.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        JsonElement finale = await p1.WaitForStageAsync("Finale");
        JsonElement teams = finale.GetProperty("data").GetProperty("teams");
        int humans = teams.GetProperty("humans").GetInt32(), ai = teams.GetProperty("ai").GetInt32();
        Assert.True(humans + ai > 1000);
        Assert.Equal(humans > ai ? "Humans" : ai > humans ? "AI" : "Tie", finale.GetProperty("data").GetProperty("winner").GetString());
        Assert.Equal(4, finale.GetProperty("data").GetProperty("roles").GetArrayLength());

        // --- the leader sends everyone back to the lobby, and the bots leave
        await p1.Connection.InvokeAsync("ContinueNight", StageSeq(p1));
        await WaitUntilAsync(() => host.States.Last().GetProperty("stage").GetString() == "Lobby");
        await WaitUntilAsync(() => host.Rosters.Last().GetArrayLength() == 2);
    }

    /// <summary>The card a phone is told is its own in this Lineup, checked against what its player wrote.</summary>
    private static async Task<string> OwnCardAsync(Client client, JsonElement lineup, string wrote)
    {
        long stageSeq = lineup.GetProperty("stageSeq").GetInt64();
        await WaitUntilAsync(() => client.Yours.Any(y => y.GetProperty("stageSeq").GetInt64() == stageSeq));
        string id = client.Yours.First(y => y.GetProperty("stageSeq").GetInt64() == stageSeq).GetProperty("answers")[0].GetString()!;
        Assert.Equal(wrote, lineup.GetProperty("data").GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id).GetProperty("text").GetString());
        return id;
    }

    /// <summary>
    /// Plays Witty Bits the way the phones do, from the states alone: answer your own prompts in each Writing stage,
    /// and vote for the first answer you did not write in each Matchup (sitting out a matchup you wrote).
    /// </summary>
    private static async Task PlayWittyBitsAsync(IReadOnlyList<(Client Client, Guid Id)> players)
    {
        HashSet<string> done = [];
        for (int i = 0; i < 2400; i++)
        {
            JsonElement state = players[0].Client.States.Last();
            if (state.GetProperty("gameId").GetString() != "witty-bits") { await Task.Delay(25); continue; }

            string stage = state.GetProperty("stage").GetString()!;
            if (stage == "Results") return;

            string key = $"{stage}{state.GetProperty("round").GetInt32()}/{state.GetProperty("step").GetInt32()}";
            if (done.Add(key))
            {
                JsonElement data = state.GetProperty("data");
                foreach ((Client client, Guid id) in players)
                {
                    string mine = $"funny take {id.ToString()[..4]}";
                    if (stage == "Writing")
                    {
                        foreach (JsonElement a in data.GetProperty("assignments").EnumerateArray())
                            if (a.GetProperty("playerIds").EnumerateArray().Any(p => p.GetGuid() == id))
                                await client.GameAsync("SubmitWittyAnswer", a.GetProperty("promptId").GetString(), $"{mine} {key}");
                    }
                    else if (stage == "Matchup")
                    {
                        bool lastBit = data.GetProperty("lastBit").GetBoolean();
                        bool author = data.GetProperty("authors").EnumerateArray().Any(p => p.GetGuid() == id);
                        if (author && !lastBit)
                        {
                            await Assert.ThrowsAnyAsync<HubException>(() => client.GameAsync("CastWittyVote", "a"));
                            continue;
                        }

                        JsonElement pick = data.GetProperty("answers").EnumerateArray()
                            .First(e => !e.GetProperty("missing").GetBoolean() && !e.GetProperty("text").GetString()!.StartsWith(mine));
                        await client.GameAsync("CastWittyVote", pick.GetProperty("id").GetString());
                    }
                }
            }
            await Task.Delay(25);
        }
        throw new TimeoutException("Witty Bits never reached its results.");
    }

    /// <summary>
    /// Plays Shout Out from the states alone: vote for the first category, buzz on every open question, and answer "a"
    /// when it is your turn. A refused buzz (too early, someone was faster) is part of the game.
    /// </summary>
    private static async Task PlayShoutOutAsync(IReadOnlyList<(Client Client, Guid Id)> players)
    {
        HashSet<string> done = [];
        for (int i = 0; i < 2400; i++)
        {
            JsonElement state = players[0].Client.States.Last();
            if (state.GetProperty("gameId").GetString() != "shout-out") { await Task.Delay(25); continue; }

            string stage = state.GetProperty("stage").GetString()!;
            if (stage == "Results") return;

            string key = $"{stage}{state.GetProperty("round").GetInt32()}/{state.GetProperty("step").GetInt32()}";
            if (done.Add(key))
            {
                JsonElement data = state.GetProperty("data");
                foreach ((Client client, Guid id) in players)
                {
                    if (stage == "Categories")
                    {
                        string first = data.GetProperty("categories")[0].GetProperty("id").GetString()!;
                        await client.GameAsync("ShoutOutCategories", new[] { first });
                    }
                    else if (stage == "Question")
                    {
                        try { await client.GameAsync("Buzz"); } catch (HubException) { }
                    }
                    else if (stage == "Buzzed" && data.GetProperty("buzzerId").GetGuid() == id)
                    {
                        await client.GameAsync("ShoutOutAnswer", "a");
                    }
                    else if (stage == "Buzzed")
                    {
                        await Assert.ThrowsAnyAsync<HubException>(() => client.GameAsync("ShoutOutAnswer", "a"));
                    }
                }
            }
            await Task.Delay(25);
        }
        throw new TimeoutException("Shout Out never reached its results.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 600; i++)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("Condition was never met.");
    }
}
