using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Turing Town's stages, in the order a game walks them (Transition stages come between the parts). The names are
/// on the wire: clients pick the scene <c>TuringTown&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class TuringTownStages
{
    public const Stage Tutorial = Stage.Tutorial;
    public const Stage Onboarding = Stage.Onboarding;
    public const Stage RapidFire = Stage.RapidFire;
    public const Stage HotTopic = Stage.HotTopic;
    public const Stage Transition = Stage.Transition;
    public const Stage Discussion = Stage.Discussion;
    public const Stage Voting = Stage.Voting;
    public const Stage Reveal = Stage.Reveal;
    public const Stage Results = Stage.Results;
}
