using TuringTown.Models;

namespace TuringTown.Services.Games;

// What an engine can do beyond playing. Each is optional: a game that has no tutorial, chat or pause does not implement
// that interface: the hub answers "That is not part of this game." for it, and the night skips it. Core finds them with
// `engine is I...`; IGameEngine itself only plays and cancels.

/// <summary>The host can pause and resume the game.</summary>
public interface IHasPause
{
    bool IsPaused { get; }

    /// <summary>Returns an error message, or null.</summary>
    Task<string?> SetPausedAsync(bool paused);
}

/// <summary>The game opens with a how-to-play the host steps through.</summary>
public interface IHasTutorial
{
    /// <summary>Returns an error message, or null.</summary>
    Task<string?> TutorialStepAsync(int step);

    /// <summary>Returns an error message, or null.</summary>
    string? TutorialDone();
}

/// <summary>The game holds a stage until the host or the leader continues (a Results screen).</summary>
public interface IAwaitsContinue
{
    /// <summary>The stage the game is holding now, or null when it is not waiting.</summary>
    string? AwaitingContinue { get; }

    /// <summary>Leaves that stage. Returns an error message, or null.</summary>
    string? Continue();
}

/// <summary>The game has a chat, and a refreshed client gets its transcript.</summary>
public interface IHasChat
{
    IReadOnlyList<ChatMessage> GetTranscript();
}

/// <summary>The game announces bots during play.</summary>
public interface IRevealsSeats
{
    /// <summary>Bots whose reveal has been announced in this game.</summary>
    IReadOnlyList<Guid> GetUnmasked();
}

/// <summary>The game tells single players something no one else sees.</summary>
public interface IHasSecrets
{
    /// <summary>What <paramref name="playerId"/> alone is told, or null.</summary>
    SecretInfo? SecretFor(Guid playerId);
}

/// <summary>A rejoining player gets back what they already did in the stage.</summary>
public interface IKnowsYourTurn
{
    YourTurn? YourTurn(Guid playerId, long stageSeq);
}

/// <summary>
/// The game's own actions (answers, votes, buzzes), sent through the hub's <c>Act</c> and checked by
/// <see cref="GameActionRouter"/> before <see cref="HandleAsync"/> runs.
/// </summary>
public interface IHasActions
{
    IReadOnlyList<GameActionSpec> Actions { get; }

    /// <summary>
    /// Applies a checked action. <paramref name="payload"/> is the action's <see cref="GameActionSpec.Payload"/> record
    /// (null when it has none). Returns the game's refusal message, or null.
    /// </summary>
    Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct);
}

/// <summary>
/// The game writes content (prompts, questions) that takes a while with the real AI. The night makes such an engine early
/// and calls <see cref="Prepare"/> while something else is on the TV, so it is ready when the game starts.
/// </summary>
public interface IPreparesContent
{
    /// <summary>
    /// Starts writing the content, once (a second call does nothing); <see cref="IGameEngine.PlayAsync"/> uses the same work.
    /// The room is still in another stage and people may come and go before the game starts, so it reads nothing about who is
    /// here. It never throws, and what it started stops when the engine is cancelled or disposed.
    /// </summary>
    void Prepare();
}

/// <summary>The game wants to know when someone connects or drops.</summary>
public interface IWatchesPresence
{
    Task NotifyPresenceChangedAsync();
}
