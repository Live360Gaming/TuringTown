namespace TuringTown.Services.Games;

/// <summary>The actions a Shout Out player sends through the hub's <c>Act</c>.</summary>
public static class ShoutOutActions
{
    public const string Categories = "categories";
    public const string Buzz = "buzz";
    public const string Answer = "answer";

    /// <summary>The trivia categories you like (up to the limit). Can be changed until the vote ends.</summary>
    public sealed record CategoriesPayload(string[]? CategoryIds);

    /// <summary>The buzzer's pick (<c>a</c> to <c>d</c>).</summary>
    public sealed record AnswerPayload(string? OptionId);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Categories, ActionAccess.Seat, [ShoutOutStages.Categories], DuplicatePolicy.Replace, typeof(CategoriesPayload))
            { NotNow = "The category vote is over.", LegacyHubMethod = "ShoutOutCategories" },
        // A buzz just after someone else's, once the question shows as buzzed, is told who was faster.
        new(Buzz, ActionAccess.Seat, [ShoutOutStages.Question, ShoutOutStages.Buzzed], DuplicatePolicy.Handler, null)
            { NotNow = "Buzzing is closed.", LegacyHubMethod = "Buzz" },
        new(Answer, ActionAccess.Seat, [ShoutOutStages.Buzzed], DuplicatePolicy.Handler, typeof(AnswerPayload))
            { NotNow = "It is not your turn to answer.", LegacyHubMethod = "ShoutOutAnswer" }
    ];
}
