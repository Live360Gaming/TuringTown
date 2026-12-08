using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>The actions a Turing Town player (or the host, or the leader) sends through the hub's <c>Act</c>.</summary>
public static class TuringTownActions
{
    public const string Onboarding = "onboarding";
    public const string RapidAnswer = "rapid-answer";
    public const string HotTopic = "hot-topic";
    public const string TransitionDone = "transition-done";
    public const string ChatSend = "chat.send";
    public const string ChatTyping = "chat.typing";
    public const string Vote = "vote";

    /// <summary>One answer per question: the written text, or the ids of the chosen options.</summary>
    public sealed record OnboardingPayload(OnboardingAnswer?[]? Answers);

    /// <summary>One of the five public answers (<c>q1</c> to <c>q5</c>), written or rewritten.</summary>
    public sealed record RapidAnswerPayload(string? QuestionId, string? Text);

    /// <summary>The hot topic answer, or a chat line.</summary>
    public sealed record TextPayload(string? Text);

    /// <summary>The part the TV finished explaining (or the leader skipped).</summary>
    public sealed record TransitionPayload(string? Beat);

    /// <summary>Started (true) or stopped (false) typing in the chat box.</summary>
    public sealed record TypingPayload(bool Typing);

    public sealed record VotePayload(Guid Target);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Onboarding, ActionAccess.Seat, [TuringTownStages.Onboarding], DuplicatePolicy.Replace, typeof(OnboardingPayload))
            { NotNow = "The form is closed.", LegacyHubMethod = "SubmitOnboarding" },
        new(RapidAnswer, ActionAccess.Seat, [TuringTownStages.RapidFire], DuplicatePolicy.Replace, typeof(RapidAnswerPayload))
            { NotNow = "The questions are closed.", LegacyHubMethod = "SubmitRapidAnswer" },
        new(HotTopic, ActionAccess.Seat, [TuringTownStages.HotTopic], DuplicatePolicy.Replace, typeof(TextPayload))
            { NotNow = "That question is closed.", LegacyHubMethod = "SubmitHotTopic" },
        new(TransitionDone, ActionAccess.HostOrLeader, [TuringTownStages.Transition], DuplicatePolicy.Handler, typeof(TransitionPayload))
            { NotNow = "That part is already over.", LegacyHubMethod = "TransitionDone" },
        new(ChatSend, ActionAccess.Seat, [TuringTownStages.Discussion], DuplicatePolicy.Handler, typeof(TextPayload))
            { NotNow = "Chat is closed right now.", LegacyHubMethod = "SendChat" },
        new(ChatTyping, ActionAccess.Seat, [TuringTownStages.Discussion], DuplicatePolicy.Replace, typeof(TypingPayload))
            { NotNow = "Chat is closed right now.", LegacyHubMethod = "SetTyping" },
        new(Vote, ActionAccess.Seat, [TuringTownStages.Voting], DuplicatePolicy.Replace, typeof(VotePayload))
            { NotNow = "Voting is closed.", LegacyHubMethod = "CastVote" }
    ];
}
