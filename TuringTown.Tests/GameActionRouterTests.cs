using System.Text.Json;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The checks every game action goes through before the game sees it (GameActionRouter), with a stand-in game: who may
/// send it, which game and stage entry it is for, its payload, and what a resend or a second "once" send gets.
/// </summary>
public class GameActionRouterTests
{
    private const string GameId = "stand-in";

    private sealed record Note(string? Text);

    private sealed class StandIn : IGameEngine, IHasActions
    {
        public int Runs;
        public Func<GameCommand, object?, Task<string?>> Handle { get; set; } = (_, _) => Task.FromResult<string?>(null);

        public string GameKey => GameId;

        public IReadOnlyList<GameActionSpec> Actions { get; } =
        [
            new("note", ActionAccess.Seat, ["Writing"], DuplicatePolicy.Replace, typeof(Note)) { NotNow = "Writing is over." },
            new("skip", ActionAccess.HostOrLeader, ["Writing"], DuplicatePolicy.Once, null),
            new("pause", ActionAccess.Host, ["Writing"], DuplicatePolicy.Handler, null)
        ];

        public Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            return Handle(command, payload);
        }

        public Task<GameResult> PlayAsync() => Task.FromResult(GameResult.Failed);
        public void Cancel() { }
        public void Dispose() { }
    }

    private sealed class Table
    {
        public Room Room { get; } = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        public StandIn Game { get; } = new();
        public GameActionRouter Router { get; } = new(null!);
        public Guid Leader { get; }
        public Guid Other { get; }

        public Table()
        {
            Assert.True(Room.TryAddPlayer(out Player? leader, out _));
            Assert.True(Room.TryAddPlayer(out Player? other, out _));
            (Leader, Other) = (leader!.Id, other!.Id);
            Enter("Writing");
        }

        public long StageSeq => Room.State.StageSeq;

        public void Enter(string stage) => Room.SetState(new GameState(GameId, stage, 0, 0, null, null));

        public Task<ActResult> Send(GameActor actor, string action, object? payload = null, long? stageSeq = null, string? id = null, string game = GameId) =>
            Router.DispatchAsync(Room, Game, actor, new ActRequest(game, stageSeq ?? StageSeq, action,
                payload is null ? default : JsonSerializer.SerializeToElement(payload), id), CancellationToken.None);
    }

    private static void Refused(ActResult result, ActError code, string message)
    {
        Assert.False(result.Ok);
        Assert.Equal((code, message), (result.Code, result.Message));
    }

    [Fact]
    public async Task Only_the_actors_an_action_names_may_send_it()
    {
        Table t = new();
        Refused(await t.Send(GameActor.Host, "note", new Note("hi")), ActError.Forbidden, "Join the room first.");
        Refused(await t.Send(GameActor.Player(t.Other), "skip"), ActError.Forbidden, "Only the host or the first player can do that.");
        Refused(await t.Send(GameActor.Player(t.Leader), "pause"), ActError.Forbidden, "Only the host can do that.");
        Assert.Equal(0, t.Game.Runs);

        Assert.True((await t.Send(GameActor.Player(t.Other), "note", new Note("hi"))).Ok);
        Assert.True((await t.Send(GameActor.Bot(t.Other), "note", new Note("hi"))).Ok);
        Assert.True((await t.Send(GameActor.Player(t.Leader), "skip")).Ok);
        Assert.True((await t.Send(GameActor.Host, "pause")).Ok);
    }

    [Fact]
    public async Task An_action_for_another_game_another_stage_entry_or_another_stage_is_refused_before_the_game_sees_it()
    {
        Table t = new();
        GameActor me = GameActor.Player(t.Other);

        Refused(await t.Send(me, "note", new Note("hi"), game: "other-game"), ActError.WrongGame, "That is not part of this game.");
        Refused(await t.Send(me, "dance"), ActError.Invalid, "That is not part of this game.");
        Refused(await t.Send(me, "note", new Note("hi"), stageSeq: t.StageSeq - 1), ActError.Stale, "That part is already over.");

        t.Enter("Voting");
        Refused(await t.Send(me, "note", new Note("hi")), ActError.NotNow, "Writing is over.");
        Refused(await new GameActionRouter(null!).DispatchAsync(t.Room, null, me, new ActRequest(GameId, t.StageSeq, "note", default), CancellationToken.None),
            ActError.NoGame, "The game has not started.");
        Assert.Equal(0, t.Game.Runs);
    }

    [Fact]
    public async Task The_payload_is_read_into_the_declared_record_and_a_bad_one_is_refused()
    {
        Table t = new();
        object? seen = null;
        t.Game.Handle = (_, payload) =>
        {
            seen = payload;
            return Task.FromResult<string?>(null);
        };
        GameActor me = GameActor.Player(t.Other);

        Assert.True((await t.Send(me, "note", new { text = "hello" })).Ok);
        Assert.Equal(new Note("hello"), seen);

        Refused(await t.Send(me, "note"), ActError.Invalid, "That action is not filled in right.");
        Refused(await t.Send(me, "note", new[] { 1, 2 }), ActError.Invalid, "That action is not filled in right.");
        Refused(await t.Send(me, "note", new { text = 12 }), ActError.Invalid, "That action is not filled in right.");
        Assert.Equal(1, t.Game.Runs);
    }

    [Fact]
    public async Task The_games_own_refusal_keeps_its_words_and_a_game_that_ends_mid_action_says_so()
    {
        Table t = new();
        GameActor me = GameActor.Player(t.Other);

        t.Game.Handle = (_, _) => Task.FromResult<string?>("Pick another player who is still in.");
        Refused(await t.Send(me, "note", new Note("x")), ActError.Rejected, "Pick another player who is still in.");

        t.Game.Handle = (_, _) => throw new OperationCanceledException();
        Refused(await t.Send(me, "note", new Note("x")), ActError.Cancelled, "The game is over.");
    }

    [Fact]
    public async Task A_resend_with_the_same_client_action_id_gets_the_first_result_and_is_not_applied_again()
    {
        Table t = new();
        GameActor me = GameActor.Player(t.Other);

        Assert.True((await t.Send(me, "note", new Note("a"), id: "n1")).Ok);
        Assert.True((await t.Send(me, "note", new Note("a"), id: "n1")).Ok);
        Assert.Equal(1, t.Game.Runs);

        // Another id, another seat or another stage entry is a new action.
        Assert.True((await t.Send(me, "note", new Note("b"), id: "n2")).Ok);
        Assert.True((await t.Send(GameActor.Player(t.Leader), "note", new Note("a"), id: "n1")).Ok);
        t.Enter("Writing");
        Assert.True((await t.Send(me, "note", new Note("a"), id: "n1")).Ok);
        Assert.Equal(4, t.Game.Runs);

        // A refusal is remembered too: the resend is answered the same way.
        t.Game.Handle = (_, _) => Task.FromResult<string?>("Too slow.");
        Refused(await t.Send(me, "note", new Note("c"), id: "n3"), ActError.Rejected, "Too slow.");
        t.Game.Handle = (_, _) => Task.FromResult<string?>(null);
        Refused(await t.Send(me, "note", new Note("c"), id: "n3"), ActError.Rejected, "Too slow.");
    }

    [Fact]
    public async Task A_once_action_runs_once_per_stage_entry_even_when_sent_twice_at_the_same_time_but_a_refusal_can_be_retried()
    {
        Table t = new();
        TaskCompletionSource<string?> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        t.Game.Handle = (_, _) => release.Task;

        Task<ActResult> host = t.Send(GameActor.Host, "skip");
        Task<ActResult> leader = t.Send(GameActor.Player(t.Leader), "skip");
        Task<ActResult> again = t.Send(GameActor.Host, "skip");
        release.SetResult(null);
        Assert.All(await Task.WhenAll(host, leader, again), r => Assert.True(r.Ok));
        // The host's two sends ran once; the leader is another actor.
        Assert.Equal(2, t.Game.Runs);

        t.Enter("Writing");
        t.Game.Handle = (_, _) => Task.FromResult<string?>("Not yet.");
        Refused(await t.Send(GameActor.Host, "skip"), ActError.Rejected, "Not yet.");
        t.Game.Handle = (_, _) => Task.FromResult<string?>(null);
        Assert.True((await t.Send(GameActor.Host, "skip")).Ok);
        Assert.Equal(4, t.Game.Runs);
    }

    [Fact]
    public async Task A_seat_that_sends_too_fast_is_refused_before_the_game_sees_it()
    {
        Table t = new();
        GameActor me = GameActor.Player(t.Other);
        for (int i = 0; i < GameActionRouter.ThrottleLimit; i++)
            Assert.True((await t.Send(me, "note", new Note($"n{i}"))).Ok);

        Refused(await t.Send(me, "note", new Note("one too many")), ActError.Rejected, "Slow down a little.");
        Assert.Equal(GameActionRouter.ThrottleLimit, t.Game.Runs);
        // Another seat, and the host, are not held up by it.
        Assert.True((await t.Send(GameActor.Player(t.Leader), "note", new Note("mine"))).Ok);
    }

    [Fact]
    public void The_throttle_window_slides()
    {
        GameActionRouter.SeatThrottle throttle = new();
        Guid seat = Guid.NewGuid();
        for (int i = 0; i < GameActionRouter.ThrottleLimit; i++) Assert.True(throttle.TryTake(seat, 1000 + i));
        Assert.False(throttle.TryTake(seat, 2000));
        Assert.True(throttle.TryTake(seat, 1000 + (long)GameActionRouter.ThrottleWindow.TotalMilliseconds));
    }
}
