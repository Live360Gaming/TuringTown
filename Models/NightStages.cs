namespace TuringTown.Models;

/// <summary>
/// The stages the game night itself owns. Every other stage belongs to a game, which declares it in its own folder.
/// </summary>
public static class NightStages
{
    public const string Lobby = "Lobby";
    public const string Planning = "Planning";
    public const string Scoreboard = "Scoreboard";
    public const string Finale = "Finale";
}
