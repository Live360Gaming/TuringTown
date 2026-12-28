using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The game night: the AI's plan, playing each game in turn on the same seats, the score, and keeping the team
/// totals secret while a bot is hidden. The games here are stand-ins, so only the night's own rules are tested.
/// </summary>
public class GameNightTests
{
    /// <summary>A game that goes straight to its Results stage and ends with whatever outcome the test gives it.</summary>
    private sealed class FakeEngine(Room room, IRoomBroadcaster broadcaster, string key, Func<Room, GameResult> outcome) : IGameEngine, IAwaitsContinue, IPreparesContent
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _cts = new();

        public bool EveryoneAliveAtStart { get; private set; }

        public bool Cancelled => _cts.IsCancellationRequested;

        /// <summary>The stage on the TV when the night let this game prepare.</summary>
        public string? PreparedDuring { get; private set; }

        public bool Disposed { get; private set; }

        public void Prepare() => PreparedDuring = $"{room.State.GameId} {room.State.Stage}";

        public string GameKey => key;

        public async Task<GameResult> PlayAsync()
        {
            EveryoneAliveAtStart = room.GetSeats().All(s => s.Alive);
            GameState state = room.SetState(new GameState(key, CommonStages.Results, 0, 0, null, null));
            await broadcaster.StateChanged(room, state);
            try
            {
                await _done.Task.WaitAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return GameResult.Failed;
            }
            return outcome(room);
        }

        public void Cancel() => _cts.Cancel();

        public string? AwaitingContinue => room.State.Stage == CommonStages.Results ? CommonStages.Results : null;

        public string? Continue()
        {
            _done.TrySetResult();
            return null;
        }

        public void Dispose()
        {
            Disposed = true;
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task The_scoreboard_can_be_paused_and_goes_on_from_the_same_time_left()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints);
        await h.AtAsync("a", CommonStages.Results);
        // A game that cannot pause says so.
        Assert.NotNull(await h.Night.SetPausedAsync(true));
        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Scoreboard);
        long left = h.Room.State.EndsAtUtcMs!.Value - h.Time.GetUtcNow().ToUnixTimeMilliseconds();

        Assert.Null(await h.Night.SetPausedAsync(true));
        Assert.True(h.Night.IsPaused);
        Assert.Equal("The game is paused.", h.Night.Continue(h.Room.State.StageSeq));
        for (int i = 0; i < 10; i++)
        {
            h.Time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(1);
        }
        Assert.Equal(NightStages.Scoreboard, h.Room.State.Stage);

        Assert.Null(await h.Night.SetPausedAsync(false));
        Assert.Null(h.Room.State.PausedAtUtcMs);
        Assert.Equal(left, h.Room.State.EndsAtUtcMs!.Value - h.Time.GetUtcNow().ToUnixTimeMilliseconds());
        await h.AtAsync("b", CommonStages.Results);
    }

    private sealed class FixedPlanner(Func<GameNightPlan> plan) : IGameNightPlanner
    {
        public List<GameNightPlanRequest> Requests { get; } = [];

        public Task<GameNightPlan> PlanAsync(GameNightPlanRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(plan());
        }
    }

    /// <summary>A room with <c>humans</c> players and a night of games "a" and "b" on a fake clock.</summary>
    private sealed class NightHarness : TestBroadcaster
    {
        public Room Room { get; }
        public FakeTimeProvider Time { get; } = new();
        public GameNight Night { get; }
        public Dictionary<string, FakeEngine> Engines { get; } = [];
        public List<(Guid PlayerId, SecretInfo Secret)> Secrets { get; } = [];

        /// <param name="lineup">The games the host picked, by id (null: the planner picks the order).</param>
        /// <param name="saboteur">The room's Saboteur setting (see <see cref="RoomSettings.Saboteur"/>).</param>
        /// <param name="random">The night's dice (null: the real ones).</param>
        public NightHarness(int humans, IGameNightPlanner planner, Func<Room, GameResult> a, Func<Room, GameResult> b,
            string[]? lineup = null, bool finalReveal = true, SaboteurMode saboteur = SaboteurMode.Off, IRandomSource? random = null, string? closeRoomWhileCreating = null)
        {
            CloseRoomWhileCreating = closeRoomWhileCreating;
            Room = TestRooms.ReadyLobby(humans, out _);
            Assert.Equal(RoomSettingsError.None, Room.TryUpdateSettings(null, null, saboteur: saboteur));
            Assert.Equal(RoomStartError.None, Room.TryStart(TestSeats.BotCountFor));

            NightGameEntry Entry(string id, Func<Room, GameResult> outcome) => new(new PlannableGame(id, id.ToUpperInvariant(), "a game"), () =>
            {
                lock (Created) Created.Add(id);
                if (FailFirstCreateOf == id && Created.Count(c => c == id) == 1) throw new InvalidOperationException("not yet");
                FakeEngine engine = new(Room, this, id, outcome);
                lock (Engines) Engines[id] = engine;
                // The room closes while this game is being made, before the night holds it as the current game.
                if (CloseRoomWhileCreating == id) Night!.Cancel();
                return engine;
            });

            GameNightOptions options = new() { PlanningMaxSeconds = 5, PlanRevealSeconds = 1, ScoreboardSeconds = 30, FinaleSeconds = 30 };
            NightGameEntry[] all = [Entry("a", a), Entry("b", b)];
            NightLineup? picked = lineup is null ? null : new NightLineup(lineup.Select(id => all.Single(e => e.Info.GameId == id)).ToArray(), finalReveal);
            Night = new GameNight(Room, all, planner, this, Time, options, NullLogger.Instance, lineup: picked, random: random);
            Night.Start();
        }

        public IReadOnlyList<PlayerSeat> Seats => Room.GetSeats();

        /// <summary>Every engine made, by game id.</summary>
        public List<string> Created { get; } = [];

        /// <summary>A game id: making it fails the first time.</summary>
        public string? FailFirstCreateOf { get; set; }

        /// <summary>A game id: the night is cancelled while that game is created. Set before the night starts.</summary>
        public string? CloseRoomWhileCreating { get; }

        public async Task UntilAsync(Func<bool> condition, string what)
        {
            for (int i = 0; i < 4000; i++)
            {
                if (condition()) return;
                Time.Advance(TimeSpan.FromMilliseconds(250));
                await Task.Delay(1);
            }
            throw new TimeoutException($"Never reached: {what} (stuck in {Room.State.GameId} {Room.State.Stage})");
        }

        public Task AtAsync(string gameId, string stage) => UntilAsync(() => Room.State.GameId == gameId && Room.State.Stage == stage, $"{gameId} {stage}");

        /// <summary>Ends the current game's Results (or the Scoreboard / Finale) the way the host's button does.</summary>
        public void Continue() => Assert.Null(Night.Continue(Room.State.StageSeq));

        public async Task PlayThroughAsync(string first, string second)
        {
            await AtAsync(first, CommonStages.Results);
            Continue();
            await AtAsync(GameIds.Night, NightStages.Scoreboard);
            Continue();
            await AtAsync(second, CommonStages.Results);
            Continue();
            await AtAsync(GameIds.Night, NightStages.Finale);
        }

        public T Last<T>(string stage)
        {
            lock (States) return (T)States.Last(s => s.Stage == stage && s.GameId == GameIds.Night).Data!;
        }

        public override Task Secret(Room room, Guid playerId, SecretInfo secret)
        {
            lock (Secrets) Secrets.Add((playerId, secret));
            return Task.CompletedTask;
        }

        /// <summary>What was broadcast, in order: "state:<stage>" or "roster".</summary>
        public List<string> Events { get; } = [];

        public override Task StateChanged(Room room, GameState state)
        {
            lock (Events) Events.Add($"state:{state.Stage}");
            return base.StateChanged(room, state);
        }

        public override Task RosterChanged(Room room)
        {
            lock (Events) Events.Add("roster");
            return Task.CompletedTask;
        }
    }

    private static GameResult NoPoints(Room _) => new(true, [], []);

    private static IGameNightPlanner Plan(params string[] order) => new FixedPlanner(() => new GameNightPlan(order, "We have a plan."));

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    [InlineData(6, 2)]
    public void A_night_seats_enough_bots_for_turing_town_and_at_least_four_players(int humans, int bots)
    {
        Assert.Equal(bots, TestSeats.BotCountFor(humans));
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(4, 6)]
    [InlineData(6, 8)]
    [InlineData(8, 10)]
    public void A_full_room_needs_a_face_per_seat(int maxHumans, int seats)
    {
        Assert.Equal(seats, TestSeats.SeatsFor(maxHumans));
    }

    [Fact]
    public async Task The_server_refuses_a_player_limit_the_character_art_cannot_seat()
    {
        int tooMany = Enumerable.Range(1, 50).First(h => TestSeats.SeatsFor(h) > Characters.All.Length);
        await using var factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("Game:MaxPlayers", tooMany.ToString()));
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task The_games_are_played_in_the_planners_order_and_the_night_ends_in_the_lobby_without_the_bots()
    {
        NightHarness h = new(2, Plan("b", "a"), NoPoints, NoPoints);

        await h.UntilAsync(() => h.States.Any(s => s.Stage == NightStages.Planning && ((PlanningData)s.Data!).Order.Count == 2), "the plan");
        PlanningData plan = h.Last<PlanningData>(NightStages.Planning);
        Assert.Equal(["b", "a"], plan.Order.Select(g => g.GameId));
        Assert.Equal("We have a plan.", plan.Line);
        Assert.Equal(4, h.Seats.Count);

        // Only the night's own stages and a game's Results can be continued.
        Assert.NotNull(h.Night.Continue(h.Room.State.StageSeq));

        await h.PlayThroughAsync("b", "a");
        Assert.Equal(["a"], h.Last<ScoreboardData>(NightStages.Scoreboard).Next is { } next ? [next.GameId] : Array.Empty<string>());

        h.Continue();
        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NightStages.Lobby, h.Room.State.Stage);
        Assert.Equal(GameIds.Night, h.Room.State.GameId);
        Assert.Equal(2, h.Seats.Count);
        Assert.DoesNotContain(h.Seats, s => s.IsBot);
    }

    [Fact]
    public async Task The_end_of_the_night_sends_the_roster_after_the_lobby_so_the_rooms_snapshot_follows()
    {
        // StateChanged does not carry RoomChanged (IRoomBroadcaster): back in the lobby the phase and the player count (now
        // without the bots) reach the clients only because the roster, and RoomChanged with it, is sent right after.
        NightHarness h = new(2, Plan("a", "b"), NoPoints, NoPoints);
        await h.PlayThroughAsync("a", "b");
        h.Continue();
        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        string[] events;
        lock (h.Events) events = [.. h.Events];
        Assert.Equal([$"state:{NightStages.Lobby}", "roster"], events[^2..]);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a", "zzz")]
    [InlineData("a")]
    public async Task A_plan_that_does_not_play_every_game_once_is_replaced_by_a_random_order(params string[] order)
    {
        NightHarness h = new(3, Plan(order), NoPoints, NoPoints);

        await h.UntilAsync(() => h.States.Any(s => s.Stage == NightStages.Planning && ((PlanningData)s.Data!).Order.Count > 0), "the plan");
        string[] played = h.Last<PlanningData>(NightStages.Planning).Order.Select(g => g.GameId).ToArray();
        Assert.Equal(["a", "b"], played.Order());

        await h.PlayThroughAsync(played[0], played[1]);
    }

    [Fact]
    public async Task A_planner_that_fails_still_gets_a_night()
    {
        NightHarness h = new(3, new FixedPlanner(() => throw new InvalidOperationException("down")), NoPoints, NoPoints);
        await h.UntilAsync(() => h.States.Any(s => s.Stage == NightStages.Planning && ((PlanningData)s.Data!).Order.Count == 2), "the fallback plan");
    }

    [Fact]
    public async Task Continue_moves_the_night_on_once_per_screen_and_never_for_a_screen_that_is_over()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints);
        await h.AtAsync("a", CommonStages.Results);
        long results = h.Room.State.StageSeq;

        // The host and the leader press at the same moment (and a phone double-taps): the night moves on once.
        string?[] answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => h.Night.Continue(results))));
        // A press that lands once the night has already moved on is refused: that screen is over.
        Assert.All(answers, a => Assert.True(a is null or "That part is already over.", a));
        Assert.Contains(answers, a => a is null);
        await h.AtAsync(GameIds.Night, NightStages.Scoreboard);
        long board = h.Room.State.StageSeq;

        // A press from the Results screen that arrives late, on the Scoreboard, is refused: the Scoreboard stays.
        Assert.NotNull(h.Night.Continue(results));
        await Task.Delay(50);
        Assert.Equal(NightStages.Scoreboard, h.Room.State.Stage);
        Assert.Equal(board, h.Room.State.StageSeq);

        // Two presses on the Scoreboard: on to game b, which is not skipped.
        Assert.Null(h.Night.Continue(board));
        Assert.Null(h.Night.Continue(board));
        await h.AtAsync("b", CommonStages.Results);
        Assert.True(h.Engines.ContainsKey("b"));

        // The same stage again, later in the night (game b's Results): a press for game a's Results is refused, and so
        // is one from a phone that came back with the Scoreboard still on its screen.
        Assert.NotNull(h.Night.Continue(results));
        Assert.NotNull(h.Night.Continue(board));
        await Task.Delay(50);
        Assert.Equal(("b", CommonStages.Results), (h.Room.State.GameId, h.Room.State.Stage));

        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Finale);
    }

    [Fact]
    public async Task A_player_voted_out_in_one_game_plays_the_next()
    {
        NightHarness h = new(3, Plan("a", "b"), room =>
        {
            room.Eliminate(room.GetSeats().First(s => !s.IsBot).Id);
            return NoPoints(room);
        }, NoPoints);

        await h.AtAsync("a", CommonStages.Results);
        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Scoreboard);
        Assert.Contains(h.Seats, s => !s.Alive);

        h.Continue();
        await h.AtAsync("b", CommonStages.Results);
        Assert.True(h.Engines["b"].EveryoneAliveAtStart);
    }

    [Fact]
    public async Task Seat_awards_count_the_average_per_seat_and_a_side_award_counts_for_that_side()
    {
        // 2 humans and 2 bots. Game "a" is a team game the bots win; game "b" gives points per seat.
        NightHarness h = new(2, Plan("a", "b"),
            room => new GameResult(true, [Award.ForTeam(Side.Ai, 1000, "won")], room.GetSeats().Where(s => s.IsBot).Select(s => s.Id).ToArray()),
            room =>
            {
                PlayerSeat[] humans = room.GetSeats().Where(s => !s.IsBot).ToArray();
                PlayerSeat[] bots = room.GetSeats().Where(s => s.IsBot).ToArray();
                return new GameResult(true,
                [
                    Award.ForSeat(humans[0].Id, 300, "points"), Award.ForSeat(humans[1].Id, 100, "points"),
                    Award.ForSeat(bots[0].Id, 500, "points"), Award.ForSeat(bots[1].Id, 0, "points")
                ], []);
            });

        await h.PlayThroughAsync("a", "b");

        FinaleData finale = h.Last<FinaleData>(NightStages.Finale);
        Assert.Equal(new TeamTotals(200, 1250), finale.Teams);
        Assert.Equal("AI", finale.Winner);
        Assert.Equal(4, finale.Roles.Count);
        Assert.Equal(2, finale.Roles.Count(r => r.WasBot));
        Assert.Equal([500, 300, 100, 0], finale.Standings.Select(s => s.Points));
    }

    [Fact]
    public async Task The_team_totals_stay_hidden_until_every_bot_has_been_unmasked()
    {
        // A points game first: nobody has been unmasked, so a team total could point at the bot.
        NightHarness hidden = new(3, Plan("a", "b"),
            room => new GameResult(true, room.GetSeats().Select(s => Award.ForSeat(s.Id, s.IsBot ? 700 : 100, "points")).ToArray(), []), NoPoints);
        await hidden.AtAsync("a", CommonStages.Results);
        hidden.Continue();
        await hidden.AtAsync(GameIds.Night, NightStages.Scoreboard);
        ScoreboardData board = hidden.Last<ScoreboardData>(NightStages.Scoreboard);
        Assert.Null(board.Teams);
        Assert.All(board.Standings, s => Assert.NotEqual(Guid.Empty, s.PlayerId));

        // A game that unmasked every bot first: the totals can be shown.
        NightHarness shown = new(3, Plan("a", "b"),
            room => new GameResult(true, [Award.ForTeam(Side.Humans, 1000, "won")], room.GetSeats().Where(s => s.IsBot).Select(s => s.Id).ToArray()), NoPoints);
        await shown.AtAsync("a", CommonStages.Results);
        shown.Continue();
        await shown.AtAsync(GameIds.Night, NightStages.Scoreboard);
        Assert.Equal(new TeamTotals(1000, 0), shown.Last<ScoreboardData>(NightStages.Scoreboard).Teams);
    }

    // ---- the Saboteur (one human secretly on the AI side; see also SaboteurTests)

    [Fact]
    public async Task With_the_saboteur_on_one_human_is_picked_and_only_they_are_told()
    {
        NightHarness h = new(4, Plan("a", "b"), NoPoints, NoPoints, saboteur: SaboteurMode.On);
        await h.AtAsync("a", CommonStages.Results);

        PlayerSeat saboteur = Assert.Single(h.Seats, s => s.IsSaboteur);
        Assert.False(saboteur.IsBot);
        (Guid told, SecretInfo secret) = Assert.Single(h.Secrets);
        Assert.Equal((saboteur.Id, "saboteur", GameIds.Night), (told, secret.Kind, secret.GameId));

        Assert.Equal(secret, h.Night.SecretFor(saboteur.Id));
        Assert.All(h.Seats.Where(s => s.Id != saboteur.Id), s => Assert.Null(h.Night.SecretFor(s.Id)));
    }

    [Theory]
    [InlineData(SaboteurMode.Off, 4, null)]
    [InlineData(SaboteurMode.On, 3, null)]                    // too few humans
    [InlineData(SaboteurMode.On, 4, new[] { "a" })]            // one game with no Finale: nobody would ever learn who
    public async Task Some_nights_have_no_saboteur(SaboteurMode mode, int humans, string[]? lineup)
    {
        NightHarness h = new(humans, Plan("a", "b"), NoPoints, NoPoints, lineup, finalReveal: false, saboteur: mode);
        await h.AtAsync("a", CommonStages.Results);

        Assert.DoesNotContain(h.Seats, s => s.IsSaboteur);
        Assert.Empty(h.Secrets);
    }

    [Theory]
    [InlineData(0.2, true)]
    [InlineData(0.8, false)]
    public async Task When_the_ai_decides_but_gives_no_answer_the_dice_decide(double roll, bool picked)
    {
        // The host picked the order, so the planner is never asked; the chance is GameNightOptions.SaboteurChance (0.5).
        NightHarness h = new(4, Plan("a", "b"), NoPoints, NoPoints, ["a", "b"], saboteur: SaboteurMode.AiDecides,
            random: new TestRandom(() => roll));
        await h.AtAsync("a", CommonStages.Results);

        Assert.Equal(picked ? 1 : 0, h.Seats.Count(s => s.IsSaboteur));
        Assert.Equal(picked ? 1 : 0, h.Secrets.Count);
    }

    [Fact]
    public async Task The_saboteur_s_points_count_for_the_ai_and_the_finale_names_them()
    {
        // 4 humans and 2 bots. Game "b" gives the Saboteur 400, the bots 250 each and every other human 100.
        NightHarness h = new(4, Plan("a", "b"), NoPoints, room => new GameResult(true,
            room.GetSeats().Select(s => Award.ForSeat(s.Id, s.IsSaboteur ? 400 : s.IsBot ? 250 : 100, "points")).ToArray(), []),
            saboteur: SaboteurMode.On);

        await h.PlayThroughAsync("a", "b");

        FinaleData finale = h.Last<FinaleData>(NightStages.Finale);
        Assert.Equal(new TeamTotals(100, 300), finale.Teams); // AI: (400 + 250 + 250) / 3
        Assert.Equal("AI", finale.Winner);
        RoleReveal role = Assert.Single(finale.Roles, r => r.Saboteur);
        Assert.Equal(h.Seats.Single(s => s.IsSaboteur).Id, role.PlayerId);
        Assert.False(role.WasBot);
        // Unmasking draws a robot: the Saboteur is a human and is never unmasked.
        Assert.DoesNotContain(role.PlayerId, h.Room.Snapshot().Unmasked);
    }

    [Theory]
    [InlineData(SaboteurMode.On, 0.2)]
    [InlineData(SaboteurMode.AiDecides, 0.8)] // nobody picked, and the screens must look the same
    public async Task While_the_night_may_have_a_saboteur_the_team_totals_stay_hidden_until_the_finale(SaboteurMode mode, double roll)
    {
        // Game "a" unmasks every bot, which would show the totals on a night without a Saboteur.
        NightHarness h = new(4, Plan("a", "b"),
            room => new GameResult(true, [Award.ForTeam(Side.Humans, 1000, "won")], room.GetSeats().Where(s => s.IsBot).Select(s => s.Id).ToArray()),
            NoPoints, ["a", "b"], saboteur: mode, random: new TestRandom(() => roll));

        await h.PlayThroughAsync("a", "b");

        Assert.Null(h.Last<ScoreboardData>(NightStages.Scoreboard).Teams);
        Assert.Null(h.Night.Context.Snapshot().Score); // the bots see no totals either
        Assert.Equal(new TeamTotals(1000, 0), h.Last<FinaleData>(NightStages.Finale).Teams);

        // Nothing before the Finale says who it is.
        List<GameState> states;
        lock (h.States) states = h.States.ToList();
        foreach (GameState state in states.Where(s => s.Stage != NightStages.Finale))
            Assert.DoesNotContain("\"saboteur\":true", System.Text.Json.JsonSerializer.Serialize(state.Data, System.Text.Json.JsonSerializerOptions.Web));
    }

    [Theory]
    [InlineData(true, 0.8)]  // the AI says yes, and the dice would have said no
    [InlineData(false, 0.2)] // the AI says no, and the dice would have said yes
    public async Task When_the_ai_decides_its_answer_is_used(bool aiSays, double roll)
    {
        FixedPlanner planner = new(() => new GameNightPlan(["a", "b"], "Ready.") { Saboteur = aiSays });
        NightHarness h = new(4, planner, NoPoints, NoPoints, saboteur: SaboteurMode.AiDecides, random: new TestRandom(() => roll));
        await h.AtAsync("a", CommonStages.Results);

        Assert.True(Assert.Single(planner.Requests).SaboteurAllowed);
        Assert.Equal(aiSays ? 1 : 0, h.Seats.Count(s => s.IsSaboteur));
    }

    [Theory]
    [InlineData(SaboteurMode.Off, 4)]
    [InlineData(SaboteurMode.On, 4)]        // the host decided
    [InlineData(SaboteurMode.AiDecides, 3)] // too few humans to have one
    public async Task The_ai_is_asked_only_when_it_may_decide(SaboteurMode mode, int humans)
    {
        FixedPlanner planner = new(() => new GameNightPlan(["a", "b"], "Ready."));
        NightHarness h = new(humans, planner, NoPoints, NoPoints, saboteur: mode);
        await h.AtAsync("a", CommonStages.Results);

        Assert.False(Assert.Single(planner.Requests).SaboteurAllowed);
    }

    [Fact]
    public async Task An_invalid_plan_leaves_the_saboteur_to_the_dice()
    {
        FixedPlanner planner = new(() => new GameNightPlan(["a", "a"], "Ready.") { Saboteur = false });
        NightHarness h = new(4, planner, NoPoints, NoPoints, saboteur: SaboteurMode.AiDecides, random: new TestRandom(() => 0.2));
        // The replacement order is random, so either game may come first.
        await h.UntilAsync(() => h.Room.State.Stage == CommonStages.Results, "the first game's Results");

        Assert.Single(h.Seats, s => s.IsSaboteur);
    }

    [Theory]
    [InlineData(SaboteurMode.AiDecides, null)]
    [InlineData(SaboteurMode.Off, "Watch out for the traitor in your midst.")]
    public async Task A_line_about_a_saboteur_is_dropped_while_there_may_be_one(SaboteurMode mode, string? shown)
    {
        FixedPlanner planner = new(() => new GameNightPlan(["a", "b"], "Watch out for the traitor in your midst.") { Saboteur = false });
        NightHarness h = new(4, planner, NoPoints, NoPoints, saboteur: mode);
        await h.AtAsync("a", CommonStages.Results);

        PlanningData planning;
        lock (h.States) planning = (PlanningData)h.States.Last(s => s.Stage == NightStages.Planning).Data!;
        Assert.Equal(shown, planning.Line);
    }

    [Fact]
    public async Task A_game_that_fails_is_skipped_and_the_night_goes_on()
    {
        NightHarness h = new(3, Plan("a", "b"), _ => GameResult.Failed, NoPoints);

        await h.AtAsync("a", CommonStages.Results);
        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Scoreboard);
        // The failed game is not listed as played, and everyone is told why it ended.
        Assert.Empty(h.Last<ScoreboardData>(NightStages.Scoreboard).Played);
        lock (h.Errors) Assert.Contains(h.Errors, e => e.Contains("A ran into a problem"));
        h.Continue();
        await h.AtAsync("b", CommonStages.Results);
        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Finale);
    }

    [Fact]
    public async Task A_game_that_throws_is_skipped_like_one_that_fails()
    {
        NightHarness h = new(3, Plan("a", "b"), _ => throw new InvalidOperationException("boom"), NoPoints);

        await h.AtAsync("a", CommonStages.Results);
        h.Continue();
        await h.AtAsync(GameIds.Night, NightStages.Scoreboard);
        h.Continue();
        await h.AtAsync("b", CommonStages.Results);
    }

    [Fact]
    public async Task Closing_the_room_stops_the_game_being_played()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints);
        await h.AtAsync("a", CommonStages.Results);

        h.Night.Cancel();
        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NightStages.Lobby, h.Room.State.Stage);
        lock (h.States) Assert.DoesNotContain(h.States, x => x.GameId == "b");
    }

    [Fact]
    public async Task Closing_the_room_between_games_cancels_the_game_about_to_start()
    {
        // Cancel lands while the game is being made, before it is the night's current game: it must still be cancelled, or it
        // writes (and plays) on in a closed room and the night never lets go of it. The night starts at once, so this is set first.
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints, closeRoomWhileCreating: "a");
        await h.UntilAsync(() => h.Engines.ContainsKey("a"), "game a created");

        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.Engines["a"].Cancelled);
        Assert.Equal(NightStages.Lobby, h.Room.State.Stage);
        Assert.False(h.Engines.ContainsKey("b"));
    }

    [Fact]
    public async Task Each_game_is_prepared_while_something_else_is_on_the_TV_and_the_same_engine_then_plays()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints);
        await h.AtAsync("a", CommonStages.Results);
        Assert.Equal($"{GameIds.Night} {NightStages.Planning}", h.Engines["a"].PreparedDuring);
        await h.UntilAsync(() => h.Engines.ContainsKey("b"), "game b made");
        Assert.NotEqual("b", h.Room.State.GameId);

        await h.PlayThroughAsync("a", "b");
        Assert.Equal(["a", "b"], h.Created);
        Assert.All(h.Engines.Values, e => Assert.True(e.Disposed));
    }

    [Fact]
    public async Task A_closed_room_stops_and_drops_the_game_that_was_prepared()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints);
        await h.AtAsync("a", CommonStages.Results);
        await h.UntilAsync(() => h.Engines.ContainsKey("b"), "game b made");
        h.Night.Cancel();
        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.Engines["b"].Cancelled);
        Assert.True(h.Engines["b"].Disposed);
    }

    [Fact]
    public async Task A_game_that_cannot_be_prepared_early_is_made_when_it_starts()
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints) { FailFirstCreateOf = "b" };
        await h.PlayThroughAsync("a", "b");
        Assert.Equal(["a", "b", "b"], h.Created);
    }

    [Fact]
    public async Task A_host_picked_order_skips_planning_but_keeps_the_scoreboard_and_finale()
    {
        bool asked = false;
        NightHarness h = new(3, new FixedPlanner(() => { asked = true; return new GameNightPlan(["a", "b"], "AI"); }), NoPoints, NoPoints,
            lineup: ["b", "a"]);

        await h.PlayThroughAsync("b", "a");
        Assert.False(asked);
        Assert.DoesNotContain(h.States, s => s.Stage == NightStages.Planning);
        Assert.Equal("a", h.Last<ScoreboardData>(NightStages.Scoreboard).Next?.GameId);
        Assert.Equal(["B", "A"], h.Night.Context.Snapshot().Games);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_single_game_ends_with_the_finale_only_when_the_final_reveal_is_on(bool finalReveal)
    {
        NightHarness h = new(3, Plan("a", "b"), NoPoints, NoPoints, lineup: ["b"], finalReveal: finalReveal);

        await h.AtAsync("b", CommonStages.Results);
        h.Continue();
        if (finalReveal)
        {
            await h.AtAsync(GameIds.Night, NightStages.Finale);
            h.Continue();
        }
        await h.Night.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(NightStages.Lobby, h.Room.State.Stage);
        Assert.False(h.Engines.ContainsKey("a"));
        Assert.DoesNotContain(h.States, s => s.Stage is NightStages.Planning or NightStages.Scoreboard);
        Assert.Equal(finalReveal, h.States.Any(s => s.Stage == NightStages.Finale));
    }

    [Fact]
    public async Task Before_the_finale_the_highlights_show_each_game_s_best_moment_and_a_few_awards_and_nothing_earlier()
    {
        NightHarness h = new(2, Plan("a", "b"),
            room =>
            {
                PlayerSeat[] humans = room.GetSeats().Where(s => !s.IsBot).ToArray();
                return new GameResult(true, [Award.ForSeat(humans[0].Id, 500, "points")], [])
                {
                    Highlights = [new Highlight("Crowd favourite", "“A cat”", "Name a pet (3 votes)", humans[1].Id)],
                    Accolades = [new Accolade("Funniest", humans[1].Id, 3, "3 votes for their jokes"), new Accolade("Funniest", humans[0].Id, 1, "1 vote")]
                };
            },
            NoPoints);

        await h.PlayThroughAsync("a", "b");

        HighlightsData shown = h.Last<HighlightsData>(NightStages.Highlights);
        PlayerSeat[] people = h.Room.GetSeats().Where(s => !s.IsBot).ToArray();
        FinaleHighlight highlight = Assert.Single(shown.Highlights);
        Assert.Equal(("a", "Crowd favourite", people[1].Alias), (highlight.GameId, highlight.Title, highlight.Alias));
        Assert.Equal([(Superlatives.Mvp, people[0].Alias), ("Funniest", people[1].Alias)], shown.Superlatives.Select(s => (s.Title, s.Alias)));

        List<GameState> states;
        lock (h.States) states = h.States.ToList();
        // Nothing of it before the Highlights, which come right before the Finale and unmask nobody (the Finale does).
        int at = states.FindIndex(s => s.Stage == NightStages.Highlights);
        Assert.DoesNotContain(states.Take(at), s => System.Text.Json.JsonSerializer.Serialize(s.Data).Contains("Crowd favourite"));
        Assert.Equal(NightStages.Finale, states.Skip(at + 1).First(s => s.GameId == GameIds.Night).Stage);
        Assert.Empty((states[at].Unmasked ?? []).Except(states[at - 1].Unmasked ?? []));
    }
}
