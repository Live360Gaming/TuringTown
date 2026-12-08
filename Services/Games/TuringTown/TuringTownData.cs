using System.Text.Json.Serialization;

namespace TuringTown.Models;

/// <summary>How a player answers an onboarding question. There is never a "correct" answer: these are opinion
/// questions. The answers are private for the whole game: no client ever receives another player's answers. They
/// only feed the bots' personas.</summary>
public enum QuestionKind
{
    Text,
    SingleChoice,
    MultiChoice
}

/// <summary>
/// One option of a choice question. Ids are <c>a</c>..<c>f</c>, assigned by the server. <paramref name="Era"/> is set
/// only on an era question (see <see cref="Eras"/>): the decade the option is typical of. It stays on the server: it is
/// never serialized, so no client ever sees it.
/// </summary>
public readonly record struct QuestionOption(string Id, string Text, bool Mature, [property: JsonIgnore] string? Era = null);

/// <summary>
/// One onboarding question. A <see cref="QuestionKind.Text"/> question has no options. A single choice has 2-6 and
/// <c>MinSelect = MaxSelect = 1</c>. A multi choice has 3-6 and <c>1 &lt;= MinSelect &lt;= MaxSelect</c>.
/// </summary>
public sealed record OnboardingQuestion(
    string Id,
    QuestionKind Kind,
    string Text,
    bool Mature,
    IReadOnlyList<QuestionOption> Options,
    int MinSelect,
    int MaxSelect)
{
    /// <summary>A free-text question.</summary>
    public OnboardingQuestion(string id, string text, bool mature)
        : this(id, QuestionKind.Text, text, mature, [], 0, 0)
    {
    }

    /// <summary>An era question: a single choice whose options all carry an era. Server-side only.</summary>
    [JsonIgnore]
    public bool IsEra => Kind == QuestionKind.SingleChoice && Options is { Count: > 0 } && Options.All(o => o.Era is not null);

    /// <summary>The era of the option picked, for an era question answered with <paramref name="optionIds"/>.</summary>
    public string? EraOf(IReadOnlyList<string>? optionIds) =>
        IsEra && optionIds is { Count: > 0 } ? Options.FirstOrDefault(o => o.Id == optionIds[0]).Era : null;
}

/// <summary>
/// A player's answer to one question: free <paramref name="Text"/> for a text question, or the chosen
/// <paramref name="OptionIds"/> for a choice question. Never both.
/// </summary>
public sealed record OnboardingAnswer(string QuestionId, string? Text, IReadOnlyList<string>? OptionIds);

/// <summary>How many questions of each kind a game asks. <paramref name="Era"/> era questions come on top of the
/// <paramref name="SingleChoice"/> ones (an era question is a single choice too, see <see cref="Eras"/>).</summary>
public readonly record struct QuestionMix(int Text, int SingleChoice, int MultiChoice, int Era = 0)
{
    public int Total => Text + SingleChoice + MultiChoice + Era;
}

/// <summary>Data for the Onboarding stage.</summary>
public readonly record struct OnboardingData(IReadOnlyList<OnboardingQuestion> Questions);

public readonly record struct VoteCount(string Alias, int Votes);

/// <summary>The three kinds of Turing Town round. The last one is always <see cref="Final"/>.</summary>
public enum RoundKind
{
    RapidFire,
    HotSeat,
    Final
}

/// <summary>
/// One bar of the suspicion meter: the votes a player has drawn so far this game, and their share of all votes cast.
/// Built only from votes, so it says nothing about roles.
/// </summary>
public readonly record struct SuspicionLevel(Guid PlayerId, string Alias, int Votes, int Percent);

/// <summary>One player's answers to the five public questions; null where they left one blank.</summary>
public sealed record PublicAnswers(Guid PlayerId, string Alias, IReadOnlyList<string?> Answers);

/// <summary>
/// Data for the RapidFire, HotTopic, Discussion and Voting stages. Each extra is set only in its own beat:
/// <see cref="Questions"/> in the five questions, <see cref="Answers"/> at the vote on them, and the hot seat's
/// <see cref="Topic"/> and <see cref="ShownAnswer"/> (which may well not be that player's own).
/// </summary>
public sealed record RoundData(RoundKind Kind, IReadOnlyList<SuspicionLevel> Meter)
{
    public PlayerInfo? HotSeat { get; init; }
    public IReadOnlyList<string>? Questions { get; init; }
    public IReadOnlyList<PublicAnswers>? Answers { get; init; }
    public string? Topic { get; init; }
    public string? ShownAnswer { get; init; }

    /// <summary>The AI host's line for the beat said over this screen (the vote on the answers, the final talk and vote).</summary>
    public string? HostLine { get; init; }
}

/// <summary>
/// Data for a Transition: the beat the TV is about to explain, and the AI host's extra on-screen line.
/// </summary>
public sealed record TransitionData(string Beat, string? HostLine, PlayerInfo? HotSeat, string? Topic, string? Answer);

/// <summary>
/// Data for the Reveal stage. Only the <paramref name="Final"/> round eliminates anyone: before it,
/// <paramref name="Eliminated"/> and <paramref name="WasBot"/> are always null and only the meter moves.
/// </summary>
public readonly record struct RevealData(PlayerInfo? Eliminated, bool? WasBot, IReadOnlyList<VoteCount> Tally, bool Final, IReadOnlyList<SuspicionLevel> Meter)
{
    /// <summary>The AI host's line for the meter, said over it; null at the verdict.</summary>
    public string? HostLine { get; init; }
}

/// <summary>Data for the Results stage. This is the first point where every role is public.</summary>
public readonly record struct ResultsData(string Winner, IReadOnlyList<RoleReveal> Roles)
{
    /// <summary>Whether the hot seat's shown answer was really theirs; null when there was no hot seat answer.</summary>
    public bool? HotSeatWasTheirs { get; init; }
}
