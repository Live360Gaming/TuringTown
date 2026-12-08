using System.Text.Json;

namespace TuringTown.Models;

/// <summary>
/// One game action sent to the hub's <c>Act</c> method: a vote, an answer, a buzz. It never says who is acting: the
/// server takes the actor from the connection. Not used yet: phase E of the game-independence plan adds <c>Act</c>.
/// </summary>
/// <param name="GameId">The game the client believes is running. A different running game refuses it (<see cref="ActError.WrongGame"/>).</param>
/// <param name="StageSeq">The stage entry the action is for (<see cref="GameState.StageSeq"/>). Any other refuses it (<see cref="ActError.Stale"/>).</param>
/// <param name="Action">The game's name for the action, such as <c>vote</c> or <c>chat.send</c>.</param>
/// <param name="Payload">The action's own fields, read into the record type the action declares.</param>
/// <param name="ClientActionId">
/// Optional. A resend with the same id in the same stage entry gets the first result back and is not applied again (a
/// resend after a reconnect).
/// </param>
public sealed record ActRequest(string GameId, long StageSeq, string Action, JsonElement Payload, string? ClientActionId = null);

/// <summary>
/// The answer to an <see cref="ActRequest"/>. A refusal is returned, not thrown, with a stable <see cref="Code"/> and
/// the text to show (for <see cref="ActError.Rejected"/>, the game's own words).
/// </summary>
public sealed record ActResult(bool Ok, ActError? Code = null, string? Message = null)
{
    public static ActResult Success { get; } = new(true);

    public static ActResult Fail(ActError code, string message) => new(false, code, message);
}

/// <summary>Why an action was refused. The names are part of the wire: add new ones at the end, never rename.</summary>
public enum ActError
{
    /// <summary>The connection has not joined the room.</summary>
    NotJoined,

    /// <summary>The seat has been taken over by another connection.</summary>
    SeatTaken,

    /// <summary>The actor may not send this action (a player sending a host action, say).</summary>
    Forbidden,

    /// <summary>No game is running.</summary>
    NoGame,

    /// <summary>Another game is running than the one named.</summary>
    WrongGame,

    /// <summary>The stage entry named is over.</summary>
    Stale,

    /// <summary>The action is not allowed in the current stage.</summary>
    NotNow,

    /// <summary>The action is unknown or its payload does not read.</summary>
    Invalid,

    /// <summary>The action was already applied and cannot be applied again.</summary>
    Duplicate,

    /// <summary>The game ended while the action was handled.</summary>
    Cancelled,

    /// <summary>The game's own rules refused it; the message says why.</summary>
    Rejected
}
