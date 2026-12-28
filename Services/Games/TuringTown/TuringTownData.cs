namespace TuringTown.Models;

/// <summary>Data for the Writing stage: the prompt everyone answers, and what a right pick is worth this round.</summary>
/// <param name="Skipped">Whether the round before was skipped because too few people answered.</param>
public sealed record TownWritingData(int Round, int Rounds, string Prompt, int Value, bool Skipped = false);

/// <summary>
/// One anonymous answer in the Lineup. <paramref name="Id"/> is the number on the card ("1", "2", ...), dealt after the
/// cards are shuffled, so neither it nor the order says who wrote the card or which round's card is whose.
/// </summary>
public readonly record struct LineupCard(string Id, string Text);

/// <summary>
/// Data for the Lineup. Nothing in it says who wrote a card: that link is the game's secret until Results. A phone learns
/// which card is its own privately (<see cref="YourTurn"/>).
/// </summary>
/// <param name="Chat">Whether the chat is open this round (from the second round on).</param>
/// <param name="Scoring">What a pick is worth as the time goes by.</param>
/// <remarks>It does not say how many of the cards are an AI's either: one or two, and the players have to work it out.</remarks>
public sealed record LineupData(int Round, int Rounds, string Prompt, int Value, bool Chat, LineupScoring Scoring, IReadOnlyList<LineupCard> Cards);

/// <summary>
/// What a right pick pays in a Lineup of <paramref name="DurationMs"/>: the round's value for <paramref name="FullMs"/>, then
/// less and less, down to <paramref name="Least"/> points. Each wrong pick costs <paramref name="WrongCost"/>.
/// </summary>
public readonly record struct LineupScoring(int DurationMs, int FullMs, int Least, int WrongCost);

/// <summary>A card after the picks: how many players picked it, and whether an AI wrote it. Never which player wrote it.</summary>
public readonly record struct RevealedCard(string Id, string Text, int Picks, bool WasAi);

/// <summary>Data for the Reveal.</summary>
/// <param name="Spotted">How many players picked an AI's card, of <paramref name="Players"/> who could pick.</param>
public sealed record LineupRevealData(int Round, int Rounds, string Prompt, int Value, IReadOnlyList<RevealedCard> Cards, int Spotted, int Players)
{
    /// <summary>Whether this is the last round, whose most-picked card decides the game.</summary>
    public bool Final { get; init; }

    /// <summary>
    /// The quickest lock-in that caught an AI, in ms from the start of the Lineup, or null. Never whose it was: only humans
    /// can have one.
    /// </summary>
    public int? FastestMs { get; init; }

    /// <summary>What a right pick is worth in the next round, or null in the last one.</summary>
    public int? NextValue { get; init; }

    /// <summary>The last round only: the card the town accused, or null when it could not agree on one.</summary>
    public string? Accused { get; init; }
}

/// <summary>A card with its author, shown at Results.</summary>
public readonly record struct AuthoredCard(string Text, Guid PlayerId, string Alias, bool WasAi, int Picks);

/// <summary>One round's prompt and every card in it, for the Results.</summary>
public sealed record AuthoredRound(int Round, string Prompt, IReadOnlyList<AuthoredCard> Cards);

/// <summary>
/// Data for the Results stage: who won (<c>Humans</c> or <c>Bots</c>), every role, and who wrote what. This is the first
/// point where an author or a role is public.
/// </summary>
public readonly record struct ResultsData(string Winner, IReadOnlyList<RoleReveal> Roles, IReadOnlyList<Standing> Standings, IReadOnlyList<AuthoredRound> Rounds);
