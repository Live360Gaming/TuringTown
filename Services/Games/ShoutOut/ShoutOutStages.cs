namespace TuringTown.Services.Games;

/// <summary>
/// Shout Out's stages. The names are on the wire: clients pick the scene <c>ShoutOut&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class ShoutOutStages
{
    public const string Tutorial = "Tutorial";
    public const string Categories = "Categories";
    public const string Question = "Question";
    public const string Buzzed = "Buzzed";
    public const string AnswerReveal = "AnswerReveal";
    public const string Results = "Results";
}
