namespace TuringTown.Models;

/// <summary>
/// The stages the game night itself owns. Every other stage belongs to a game, which declares it in its own folder.
/// </summary>
public static class NightStages
{
    public const Stage Lobby = Stage.Lobby;
    public const Stage Planning = Stage.Planning;
    public const Stage Scoreboard = Stage.Scoreboard;
    public const Stage Finale = Stage.Finale;
}
