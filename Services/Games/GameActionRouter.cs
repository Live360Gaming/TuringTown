using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
public sealed class GameActionRouter(GameCoordinator games, ILogger<GameActionRouter>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    public const string NotPartOfThisGame = "That is not part of this game.";

    /// <summary>The JSON the hub uses (web names, enums as strings), so a payload reads the way hub arguments do.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly ActResult NoGame = ActResult.Fail(ActError.NoGame, "The game has not started.");

    private readonly ConditionalWeakTable<Room, ActionLog> _logs = new();

    /// <summary>An action sent through the hub's <c>Act</c>.</summary>
    public Task<ActResult> DispatchAsync(Room room, GameActor actor, ActRequest request, CancellationToken ct = default)
    {
        games.TryGetEngine(room, out IGameEngine? engine);
        return DispatchAsync(room, engine, actor, request, ct);
    }

    /// <summary>
    /// An action sent through one of the hub methods that came before <c>Act</c>: for the running game and its current
    /// stage entry (old clients never sent them), and counted (<c>hub.legacy_calls</c>) so the shims can go once unused.
    /// The metric is not exported anywhere yet, so each call is also logged: the production log is where to check.
    /// </summary>
    public Task<ActResult> DispatchLegacyAsync(Room room, GameActor actor, string hubMethod, object payload, CancellationToken ct = default)
    {
        GameMetrics.LegacyCalls.Add(1, new KeyValuePair<string, object?>("method", hubMethod));
        _logger.LogWarning("Legacy hub call {HubMethod}: a client still uses a game method from before Act", hubMethod);
        if (!games.TryGetEngine(room, out IGameEngine? engine) || engine is null) return Task.FromResult(NoGame);
        if ((engine as IHasActions)?.Actions.FirstOrDefault(a => a.LegacyHubMethod == hubMethod) is not { } spec)
            return Task.FromResult(ActResult.Fail(ActError.Invalid, NotPartOfThisGame));

        ActRequest request = new(engine.GameKey, room.State.StageSeq, spec.Name, JsonSerializer.SerializeToElement(payload, Json));
        return DispatchAsync(room, engine, actor, request, ct);
    }

    internal async Task<ActResult> DispatchAsync(Room room, IGameEngine? engine, GameActor actor, ActRequest request, CancellationToken ct)
    {
        if (engine is null) return NoGame;
        if (request.GameId != engine.GameKey) return ActResult.Fail(ActError.WrongGame, NotPartOfThisGame);
        if (engine is not IHasActions game || game.Actions.FirstOrDefault(a => a.Name == request.Action) is not { } spec)
            return ActResult.Fail(ActError.Invalid, NotPartOfThisGame);
        if (Refusal(room, actor, spec.Access) is { } forbidden) return forbidden;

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

        GameCommand command = new(actor, state.StageSeq, spec.Name, request.Payload, request.ClientActionId);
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
}

public static class GameMetrics
{
    public const string MeterName = "TuringTown.Games";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Calls to a hub method that <c>Act</c> replaced, by method. The shims go once this stays at zero.</summary>
    public static readonly Counter<long> LegacyCalls = Meter.CreateCounter<long>("hub.legacy_calls");
}
