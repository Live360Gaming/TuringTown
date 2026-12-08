using TuringTown.Models;

namespace TuringTown.Services.Games;

// What an engine can do beyond playing. Each is optional: a game that has no tutorial, chat or pause does not implement
// that interface, and the hub and the night answer "That is not part of this game." for it, as they do today. Core finds
// them with `engine is I...`. Not used yet: phase D2 of the game-independence plan moves the members of IGameEngine
// here. The signatures are today's, so that move changes no caller.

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
    StageId? AwaitingContinue { get; }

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

/// <summary>The game wants to know when someone connects or drops.</summary>
public interface IWatchesPresence
{
    Task NotifyPresenceChangedAsync();
}
