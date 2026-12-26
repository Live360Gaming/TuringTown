namespace TuringTown.Services.Games;

/// <summary>
/// The points of one Lineup. It works on cards and picks only, so it can be tested without a room.
///
/// Every pick pays one human the round's value: the player who picked, when an AI wrote the card, otherwise the card's
/// author. So the humans' average does not depend on how well they guess; the AI team's award is what moves with it
/// (see <see cref="AiAward"/>).
/// </summary>
internal static class CardScoring
{
    public readonly record struct Card(string Id, Guid Author, bool WasAi);

    /// <param name="Picks">How many players picked each card (every card is listed).</param>
    /// <param name="Seats">What each human earned this round; a seat that earned nothing is not listed.</param>
    /// <param name="Ai">What the AI team earned.</param>
    /// <param name="Spotted">How many players picked an AI's card.</param>
    public sealed record Score(IReadOnlyDictionary<string, int> Picks, IReadOnlyDictionary<Guid, int> Seats, int Ai, int Spotted);

    /// <param name="picks">Each human's pick (never their own card, and never a bot's pick).</param>
    /// <param name="players">How many humans could pick. One who did not pick missed.</param>
    public static Score Round(IReadOnlyList<Card> cards, IReadOnlyDictionary<Guid, string> picks, int players, int value)
    {
        Dictionary<string, Card> byId = cards.ToDictionary(c => c.Id);
        Dictionary<string, int> counts = cards.ToDictionary(c => c.Id, _ => 0);
        Dictionary<Guid, int> seats = [];
        int spotted = 0;
        foreach ((Guid player, string id) in picks)
        {
            Card card = byId[id];
            counts[id]++;
            Guid paid = card.WasAi ? player : card.Author;
            seats[paid] = seats.GetValueOrDefault(paid) + value;
            if (card.WasAi) spotted++;
        }

        return new Score(counts, seats, AiAward(cards.Count, cards.Count(c => !c.WasAi), players, spotted, value), spotted);
    }

    /// <summary>
    /// The AI team's award: the round's value times the share of players who missed, scaled by (cards - 1) / (human cards - 1)
    /// so that blind guessing pays it exactly the round's value, whatever the number of players. That is also what the
    /// humans average when everyone picks, so guessing better than chance is what wins a round.
    /// </summary>
    internal static int AiAward(int cards, int humanCards, int players, int spotted, int value)
    {
        if (players <= 0) return 0;
        double missed = (players - spotted) / (double)players;
        double scale = humanCards <= 1 ? 1 : (cards - 1) / (double)(humanCards - 1);
        return (int)Math.Round(value * missed * scale, MidpointRounding.AwayFromZero);
    }

    /// <summary>The one card with the most picks, or null on a tie or when nobody picked.</summary>
    public static string? MostPicked(IReadOnlyDictionary<string, int> picks)
    {
        string[] top = Top(picks);
        return top.Length == 1 ? top[0] : null;
    }

    /// <summary>
    /// The card the last round accuses: the most-picked one. An AI's card that is among the most-picked is accused even in a
    /// tie (so the rule can be said in one line: "if the most-picked card is an AI's, the humans win"). A tie between human
    /// cards goes to the author picked most in the earlier rounds. Null when that does not settle it, or nobody picked.
    /// </summary>
    /// <param name="earlier">How often each author's cards were picked in the earlier rounds.</param>
    public static string? Accused(IReadOnlyList<Card> cards, IReadOnlyDictionary<string, int> picks, Func<Guid, int> earlier)
    {
        string[] top = Top(picks);
        if (top.Length <= 1) return top.FirstOrDefault();

        Card[] tied = cards.Where(c => top.Contains(c.Id)).ToArray();
        if (tied.Any(c => c.WasAi)) return tied.First(c => c.WasAi).Id;

        int most = tied.Max(c => earlier(c.Author));
        Card[] suspected = tied.Where(c => earlier(c.Author) == most).ToArray();
        return suspected.Length == 1 ? suspected[0].Id : null;
    }

    private static string[] Top(IReadOnlyDictionary<string, int> picks)
    {
        int max = picks.Count == 0 ? 0 : picks.Values.Max();
        return max == 0 ? [] : picks.Where(p => p.Value == max).Select(p => p.Key).ToArray();
    }
}
