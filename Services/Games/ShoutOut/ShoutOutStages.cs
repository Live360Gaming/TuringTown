using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Shout Out's stages. The names are on the wire: clients pick the scene <c>ShoutOut&lt;Role&gt;&lt;Stage&gt;</c>.
/// </summary>
public static class ShoutOutStages
{
    public const Stage Tutorial = Stage.Tutorial;
    public const Stage Categories = Stage.Categories;
    public const Stage Question = Stage.Question;
    public const Stage Buzzed = Stage.Buzzed;
    public const Stage AnswerReveal = Stage.AnswerReveal;
    public const Stage Results = Stage.Results;
}
