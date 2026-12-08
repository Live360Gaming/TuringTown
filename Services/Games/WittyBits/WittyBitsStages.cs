using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Witty Bits' stages. The names are on the wire: clients pick the scene <c>WittyBits&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class WittyBitsStages
{
    public const Stage Tutorial = Stage.Tutorial;
    public const Stage Writing = Stage.Writing;
    public const Stage Matchup = Stage.Matchup;
    public const Stage MatchupResult = Stage.MatchupResult;
    public const Stage Results = Stage.Results;
}
