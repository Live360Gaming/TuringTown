namespace TuringTown.Services.Games;

/// <summary>
/// Witty Bits' stages. The names are on the wire: clients pick the scene <c>WittyBits&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class WittyBitsStages
{
    public const string Tutorial = "Tutorial";
    public const string Writing = "Writing";
    public const string Matchup = "Matchup";
    public const string MatchupResult = "MatchupResult";
    public const string Results = "Results";
}
