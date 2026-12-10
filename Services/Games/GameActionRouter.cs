using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Checks a game action and hands it to the running game. In order: a game is running (<see cref="ActError.NoGame"/>)
/// and it is the game named (<see cref="ActError.WrongGame"/>); the game has the action (<see cref="ActError.Invalid"/>);
/// the actor may send it (<see cref="ActError.Forbidden"/>); it is for the current stage entry
/// (<see cref="ActError.Stale"/>) in a stage the action allows (<see cref="ActError.NotNow"/>); its payload reads
/// (<see cref="ActError.Invalid"/>). A resend with the same client action id in the same stage entry, or a second send of
/// a <see cref="DuplicatePolicy.Once"/> action, gets the first result back without running again. The game's own rules
/// stay in its handler (<see cref="ActError.Rejected"/>, with its words).
///
/// The actor comes from the connection only (the hub builds it). Seat ownership (a seat taken over by another
/// connection) is checked by the hub before it builds the actor. The router adds no lock of its own: the game's handler
/// keeps its own.
/// </summary>
public sealed class GameActionRouter(GameCoordinator games)
{
    public const string NotPartOfThisGame = "That is not part of this game.";

    /// <summary>The JSON the hub uses (web names, enums as strings), so a payload reads the way hub arguments do.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly ActResult NoGame = ActResult.Fail(ActError.NoGame, "The game has not started.");

    private readonly ConditionalWeakTable<Room, ActionLog> _logs = new();
    private readonly ConditionalWeakTable<Room, SeatThrottle> _throttles = new();

    /// <summary>
    /// The most actions one seat may send in <see cref="ThrottleWindow"/>. Far above what a person does (a form, a few
    /// answers, typing and chat), but a phone stuck in a loop is refused before any handler (and the content filter,
    /// which can be a paid call) runs.
    /// </summary>
    internal const int ThrottleLimit = 30;

    internal static readonly TimeSpan ThrottleWindow = TimeSpan.FromSeconds(10);

    internal static readonly ActResult TooFast = ActResult.Fail(ActError.Rejected, "Slow down a little.");

    /// <summary>An action sent through the hub's <c>Act</c>.</summary>
    public Task<ActResult> DispatchAsync(Room room, GameActor actor, ActRequest request, CancellationToken ct = default)
    {
        games.TryGetEngine(room, out IGameEngine? engine);
        return DispatchAsync(room, engine, actor, request, ct);
    }

    internal async Task<ActResult> DispatchAsync(Room room, IGameEngine? engine, GameActor actor, ActRequest request, CancellationToken ct)
    {
        if (engine is null) return NoGame;
        if (request.GameId != engine.GameKey) return ActResult.Fail(ActError.WrongGame, NotPartOfThisGame);
        if (engine is not IHasActions game || game.Actions.FirstOrDefault(a => a.Name == request.Action) is not { } spec)
            return ActResult.Fail(ActError.Invalid, NotPartOfThisGame);
        if (Refusal(room, actor, spec.Access) is { } forbidden) return forbidden;
        if (actor.Seat is { } seat && !_throttles.GetValue(room, _ => new SeatThrottle()).TryTake(seat, Environment.TickCount64)) return TooFast;

        GameState state = room.State;
        if (request.StageSeq != state.StageSeq) return ActResult.Fail(ActError.Stale, "That part is already over.");
        if (!spec.Stages.Contains(state.Stage)) return ActResult.Fail(ActError.NotNow, spec.NotNow);

        object? payload = null;
        if (spec.Payload is not null)
        {
            try
            {
                payload = request.Payload.ValueKind is JsonValueKind.Undefined ? null : request.Payload.Deserialize(spec.Payload, Json);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                payload = null;
            }

            if (payload is null) return ActResult.Fail(ActError.Invalid, "That action is not filled in right.");
        }

        GameCommand command = new(actor, spec.Name);
        string who = actor.Seat?.ToString("N") ?? "host";
        string? onceKey = spec.Duplicates == DuplicatePolicy.Once ? $"{who}|once|{spec.Name}" : null;
        string? idKey = request.ClientActionId is { Length: > 0 } id ? $"{who}|id|{id}" : null;
        if (onceKey is null && idKey is null) return await RunAsync(game, command, payload, ct);

        ActionLog log = _logs.GetValue(room, _ => new ActionLog());
        (Task<ActResult> earlier, TaskCompletionSource<ActResult>? mine) = log.Claim(state.StageSeq, onceKey, idKey);
        if (mine is null) return await earlier;

        // Run outside the log's lock, so a game's handler never waits on it.
        ActResult result;
        try
        {
            result = await RunAsync(game, command, payload, ct);
        }
        catch (Exception ex)
        {
            // A handler that throws leaves nothing behind for a resend to wait on.
            log.Forget(state.StageSeq, onceKey);
            log.Forget(state.StageSeq, idKey);
            mine.SetException(ex);
            throw;
        }

        // A refused "once" action may be tried again; a resend of the same client action id gets the same answer.
        if (!result.Ok && onceKey is not null) log.Forget(state.StageSeq, onceKey);
        mine.SetResult(result);
        return result;
    }

    private static async Task<ActResult> RunAsync(IHasActions game, GameCommand command, object? payload, CancellationToken ct)
    {
        try
        {
            string? error = await game.HandleAsync(command, payload, ct);
            return error is null ? ActResult.Success : ActResult.Fail(ActError.Rejected, error);
        }
        catch (OperationCanceledException)
        {
            return ActResult.Fail(ActError.Cancelled, "The game is over.");
        }
    }

    private static ActResult? Refusal(Room room, GameActor actor, ActionAccess access)
    {
        bool host = actor.Kind == ActorKind.Host;
        bool leader = actor is { Kind: ActorKind.Player, Seat: { } seat } && room.IsLeader(seat);
        return access switch
        {
            ActionAccess.Host when !host => ActResult.Fail(ActError.Forbidden, "Only the host can do that."),
            ActionAccess.Leader when !leader => ActResult.Fail(ActError.Forbidden, "Only the first player can do that."),
            ActionAccess.HostOrLeader when !host && !leader => ActResult.Fail(ActError.Forbidden, "Only the host or the first player can do that."),
            ActionAccess.Seat when actor.Seat is null => ActResult.Fail(ActError.Forbidden, "Join the room first."),
            _ => null
        };
    }

    /// <summary>The results of the current stage entry's resends and "once" actions, per room. Cleared on a new stage entry.</summary>
    private sealed class ActionLog
    {
        private const int MaxEntries = 512;
        private readonly Dictionary<string, Task<ActResult>> _runs = [];
        private long _stageSeq = -1;

        /// <summary>The earlier run for one of the keys, or a new one the caller must complete.</summary>
        public (Task<ActResult> Earlier, TaskCompletionSource<ActResult>? Mine) Claim(long stageSeq, string? onceKey, string? idKey)
        {
            lock (_runs)
            {
                if (stageSeq != _stageSeq || _runs.Count >= MaxEntries)
                {
                    _runs.Clear();
                    _stageSeq = stageSeq;
                }

                if (idKey is not null && _runs.TryGetValue(idKey, out Task<ActResult>? sent)) return (sent, null);
                if (onceKey is not null && _runs.TryGetValue(onceKey, out Task<ActResult>? done)) return (done, null);

                TaskCompletionSource<ActResult> run = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (idKey is not null) _runs[idKey] = run.Task;
                if (onceKey is not null) _runs[onceKey] = run.Task;
                return (run.Task, run);
            }
        }

        public void Forget(long stageSeq, string? key)
        {
            if (key is null) return;
            lock (_runs)
                if (stageSeq == _stageSeq) _runs.Remove(key);
        }
    }

    /// <summary>When each seat sent its recent actions (a sliding window of <see cref="ThrottleWindow"/>), per room.</summary>
    internal sealed class SeatThrottle
    {
        private readonly Dictionary<Guid, Queue<long>> _sent = [];

        /// <summary>Records an action at <paramref name="nowMs"/>, or returns false if the seat already sent <see cref="ThrottleLimit"/> in the window.</summary>
        public bool TryTake(Guid seat, long nowMs)
        {
            lock (_sent)
            {
                if (!_sent.TryGetValue(seat, out Queue<long>? times)) _sent[seat] = times = new Queue<long>();
                while (times.Count > 0 && nowMs - times.Peek() >= (long)ThrottleWindow.TotalMilliseconds) times.Dequeue();
                if (times.Count >= ThrottleLimit) return false;
                times.Enqueue(nowMs);
                return true;
            }
        }
    }
}
