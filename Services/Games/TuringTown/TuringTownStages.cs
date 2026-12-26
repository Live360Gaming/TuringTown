namespace TuringTown.Services.Games;

/// <summary>
/// Turing Town's stages: after the hook, every round is Writing, Lineup, Reveal, and the game ends on Results. The names
/// are on the wire: clients pick the scene <c>TuringTown&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class TuringTownStages
{
    public const string Tutorial = "Tutorial";
    public const string Writing = "Writing";
    public const string Lineup = "Lineup";
    public const string Reveal = "Reveal";
    public const string Results = "Results";
}
