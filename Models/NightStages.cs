namespace TuringTown.Models;

/// <summary>
/// The stages the game night itself owns. Every other stage belongs to a game, which declares it in its own folder.
/// </summary>
public static class NightStages
{
    public const string Lobby = "Lobby";
    public const string Planning = "Planning";
    public const string Scoreboard = "Scoreboard";

    /// <summary>Before the Finale: each game's best moments and a few awards. Nothing is unmasked yet.</summary>
    public const string Highlights = "Highlights";

    public const string Finale = "Finale";
}
