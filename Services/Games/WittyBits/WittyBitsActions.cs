namespace TuringTown.Services.Games;

/// <summary>The actions a Witty Bits player sends through the hub's <c>Act</c>.</summary>
public static class WittyBitsActions
{
    public const string Answer = "answer";
    public const string Vote = "vote";

    /// <summary>The answer to one of your prompts, written or rewritten.</summary>
    public sealed record AnswerPayload(string? PromptId, string? Text);

    /// <summary>One answer in the current matchup, by its id (<c>a</c>, <c>b</c>, ...).</summary>
    public sealed record VotePayload(string? AnswerId);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Answer, ActionAccess.Seat, [WittyBitsStages.Writing], DuplicatePolicy.Replace, typeof(AnswerPayload))
            { NotNow = "Writing time is over.", LegacyHubMethod = "SubmitWittyAnswer" },
        new(Vote, ActionAccess.Seat, [WittyBitsStages.Matchup], DuplicatePolicy.Replace, typeof(VotePayload))
            { NotNow = "Voting is closed.", LegacyHubMethod = "CastWittyVote" }
    ];
}
