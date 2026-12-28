namespace TuringTown.Models;

// The stage data of Shout Out, the buzz-in trivia game (see docs/shout-out.md). Like every stage's data it is sent to
// every screen, so it never says which seat is a bot.

/// <summary>
/// A trivia category the room can vote for. One the AI made up for this game (say "90s cartoons") has a
/// <paramref name="Genre"/>: the built-in category it belongs to, so the built-in questions can stand in for it. It
/// stays on the server.
/// </summary>
public readonly record struct TriviaCategory(string Id, string Name, [property: System.Text.Json.Serialization.JsonIgnore] string? Genre = null);

/// <summary>One answer to a trivia question. Ids are <c>a</c>..<c>d</c>.</summary>
public readonly record struct TriviaOption(string Id, string Text);

/// <summary>The Categories stage: pick up to <paramref name="MaxPicks"/> of the categories.</summary>
public readonly record struct CategoriesData(IReadOnlyList<TriviaCategory> Categories, int MaxPicks);

/// <summary>
/// A question that is up (the Question stage) or being answered (the Buzzed stage). Buzzing opens at
/// <paramref name="BuzzOpensAtUtcMs"/>, after a moment to read; a buzz before then freezes the
/// player until <see cref="FreezeMs"/> after it opens.
/// <paramref name="Out"/> are the players who already got this one wrong (they cannot buzz again).
/// <paramref name="BuzzerId"/> and <paramref name="BuzzerAlias"/> are set in the Buzzed stage.
/// </summary>
public sealed record TriviaQuestionData(
    int Index,
    int Count,
    bool Double,
    string Category,
    string Text,
    IReadOnlyList<TriviaOption> Options,
    long BuzzOpensAtUtcMs,
    IReadOnlyList<Guid> Out,
    Guid? BuzzerId = null,
    string? BuzzerAlias = null) : IMovesWithPause
{
    /// <summary>The question read aloud, for the TV to play (<c>/api/speech/{id}</c>): only as it first goes up, and only when a clip was made.</summary>
    public string? Speech { get; init; }

    /// <summary>How long after buzzing opens a player who pressed too early stays frozen, so their phone can show it.</summary>
    public int FreezeMs { get; init; }

    public object MovedBy(long ms) => this with { BuzzOpensAtUtcMs = BuzzOpensAtUtcMs + ms };
}

/// <summary>One buzz on a question and how it went.</summary>
public readonly record struct TriviaAttempt(Guid PlayerId, string Alias, string? OptionId, bool Correct, int Points);

/// <summary>The AnswerReveal stage: the right answer and every attempt, in buzz order.</summary>
public sealed record AnswerRevealData(
    int Index,
    int Count,
    string Category,
    string Text,
    IReadOnlyList<TriviaOption> Options,
    string CorrectId,
    IReadOnlyList<TriviaAttempt> Attempts,
    IReadOnlyList<Standing> Leaders);

/// <summary>The end of Shout Out: everyone's points this game.</summary>
public readonly record struct ShoutOutResultsData(IReadOnlyList<Standing> Standings);
