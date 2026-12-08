namespace TuringTown.Services.Games;

/// <summary>
/// Close Call's stages. The names are on the wire: clients pick the scene <c>CloseCall&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class CloseCallStages
{
    public const string Guess = "Guess";
    public const string Spread = "Spread";
    public const string Podium = "Podium";
}
