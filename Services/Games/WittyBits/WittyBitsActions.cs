namespace TuringTown.Services.Games;

/// <summary>The actions a Witty Bits player sends through the hub's <c>Act</c>.</summary>
public static class WittyBitsActions
{
    public const string Answer = "answer";
    public const string Vote = "vote";
    public const string ChatSend = "chat.send";
    public const string ChatTyping = "chat.typing";

    /// <summary>The stages the chat is open in: while everyone writes, votes, and sees who wrote what.</summary>
    public static readonly string[] ChatStages = [WittyBitsStages.Writing, WittyBitsStages.Matchup, WittyBitsStages.MatchupResult];

    /// <summary>The answer to one of your prompts, written or rewritten.</summary>
    public sealed record AnswerPayload(string? PromptId, string? Text);

    /// <summary>One answer in the current matchup, by its id (<c>a</c>, <c>b</c>, ...).</summary>
    public sealed record VotePayload(string? AnswerId);

    /// <summary>A chat line.</summary>
    public sealed record ChatPayload(string? Text);

    /// <summary>Started (true) or stopped (false) typing in the chat box.</summary>
    public sealed record TypingPayload(bool Typing);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Answer, ActionAccess.Seat, [WittyBitsStages.Writing], DuplicatePolicy.Replace, typeof(AnswerPayload))
            { NotNow = "Writing time is over." },
        new(Vote, ActionAccess.Seat, [WittyBitsStages.Matchup], DuplicatePolicy.Replace, typeof(VotePayload))
            { NotNow = "Voting is closed." },
        new(ChatSend, ActionAccess.Seat, ChatStages, DuplicatePolicy.Handler, typeof(ChatPayload))
            { NotNow = "Chat is closed right now." },
        new(ChatTyping, ActionAccess.Seat, ChatStages, DuplicatePolicy.Replace, typeof(TypingPayload))
            { NotNow = "Chat is closed right now." }
    ];
}
