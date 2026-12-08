namespace TuringTown.Services.Games;

/// <summary>
/// Turing Town's stages, in the order a game walks them (Transition stages come between the parts). The names are
/// on the wire: clients pick the scene <c>TuringTown&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class TuringTownStages
{
    public const string Tutorial = "Tutorial";
    public const string Onboarding = "Onboarding";
    public const string RapidFire = "RapidFire";
    public const string HotTopic = "HotTopic";
    public const string Transition = "Transition";
    public const string Discussion = "Discussion";
    public const string Voting = "Voting";
    public const string Reveal = "Reveal";
    public const string Results = "Results";
}
