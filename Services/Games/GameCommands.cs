using System.Text.Json;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Who sends a game action. It is never read from a client's payload: the hub builds it from the connection (the host,
/// or the seat that connection holds), and only engine code can build a <see cref="Bot"/> actor.
/// </summary>
public sealed record GameActor
{
    private GameActor(ActorKind kind, Guid? seat)
    {
        Kind = kind;
        Seat = seat;
    }

    public ActorKind Kind { get; }

    /// <summary>The seat acting: set for a player or a bot, null for the host.</summary>
    public Guid? Seat { get; }

    /// <summary>The room's TV, proven by its host token when it joined.</summary>
    public static GameActor Host { get; } = new(ActorKind.Host, null);

    /// <summary>A human, in the seat the connection joined with its player token.</summary>
    public static GameActor Player(Guid seat) => new(ActorKind.Player, RequireSeat(seat));

    /// <summary>A bot acting for its seat. Internal, so no hub or controller code outside this assembly can make one.</summary>
    internal static GameActor Bot(Guid seat) => new(ActorKind.Bot, RequireSeat(seat));

    private static Guid RequireSeat(Guid seat) =>
        seat == Guid.Empty ? throw new ArgumentException("An acting seat needs its id.", nameof(seat)) : seat;
}

public enum ActorKind
{
    Host,
    Player,
    Bot
}

/// <summary>Who may send an action. Game rules beyond this (alive, not your own answer) stay in the game's handler.</summary>
public enum ActionAccess
{
    /// <summary>Only the host.</summary>
    Host,

    /// <summary>Only the leader (the first human to join).</summary>
    Leader,

    /// <summary>The host or the leader.</summary>
    HostOrLeader,

    /// <summary>A player or a bot, for its own seat.</summary>
    Seat
}

/// <summary>What a second send of the same action in the same stage entry does.</summary>
public enum DuplicatePolicy
{
    /// <summary>The latest wins (rewriting an answer).</summary>
    Replace,

    /// <summary>The first wins; a later send gets the same result back and changes nothing (continue).</summary>
    Once,

    /// <summary>The game decides (votes, buzzes).</summary>
    Handler
}

/// <summary>
/// One action a game accepts, declared by the game. The router checks <see cref="Access"/>, <see cref="Stages"/> and
/// the stage entry before the game's handler runs, and reads the payload into <see cref="Payload"/>.
/// </summary>
/// <param name="Name">The action's name in <see cref="ActRequest.Action"/>.</param>
/// <param name="Stages">Every stage in which the game may accept it. Elsewhere the router answers <see cref="NotNow"/>.</param>
/// <param name="Payload">The record the payload is read into, or null when the action carries none.</param>
public sealed record GameActionSpec(string Name, ActionAccess Access, IReadOnlyList<string> Stages, DuplicatePolicy Duplicates, Type? Payload)
{
    /// <summary>What a player is told when they send it in another stage (the game's own words).</summary>
    public string NotNow { get; init; } = "You cannot do that right now.";

    /// <summary>
    /// The hub method that sent this action before <c>Act</c> existed, if any. That method stays as a shim for one release
    /// (see docs/game-flow.md) and routes here.
    /// </summary>
    public string? LegacyHubMethod { get; init; }
}

/// <summary>An action as a game's handler gets it: checked, with a trusted actor and the stage entry it is for.</summary>
public sealed record GameCommand(GameActor Actor, long StageSeq, string Action, JsonElement Payload, string? ClientActionId = null);
