using System.ComponentModel.DataAnnotations;

namespace TuringTown.Services.Games;

/// <summary>
/// Timings for a game night, bound from the optional "GameNight" section of appsettings.json.
/// </summary>
public sealed class GameNightOptions
{
    public const string SectionName = "GameNight";

    /// <summary>The longest the AI may take to choose the games. After this the order is random.</summary>
    public int PlanningMaxSeconds { get; set; } = 15;

    /// <summary>How long the TV shows the chosen order before the first game starts.</summary>
    public int PlanRevealSeconds { get; set; } = 6;

    /// <summary>The Scoreboard between games (the host or leader can continue sooner).</summary>
    public int ScoreboardSeconds { get; set; } = 12;

    /// <summary>The Highlights before the Finale, when the games gave any (the host or leader can move on sooner).</summary>
    public int HighlightsSeconds { get; set; } = 15;

    /// <summary>The Finale (the host or leader can return to the lobby sooner).</summary>
    public int FinaleSeconds { get; set; } = 45;

    /// <summary>The fewest humans a night needs before one of them can be the Saboteur (<see cref="Models.SaboteurMode"/>).</summary>
    public int SaboteurMinHumans { get; set; } = 4;

    /// <summary>
    /// When the AI team decides but gives no answer (its plan is missing, or the host picked the order): the chance of
    /// a Saboteur tonight, from 0 to 1.
    /// </summary>
    [Range(0.0, 1.0)]
    public double SaboteurChance { get; set; } = 0.5;

    public GameNightOptions Clone() => (GameNightOptions)MemberwiseClone();
}
