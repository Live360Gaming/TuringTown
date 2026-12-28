namespace TuringTown.Services.Games;

/// <summary>
/// The points of one Lineup. It works on cards and picks only, so it can be tested without a room.
///
/// Every player picks any number of cards. A right one pays the round's value, less the longer the player took to lock in
/// (see <see cref="Speed"/>); a wrong one costs a fixed part of it. A round never costs a player points, and nobody earns
/// anything for having their own card picked.
/// </summary>
internal static class CardScoring
{
    /// <summary>The most cards of a round an AI writes. More picks than this cannot all be right.</summary>
    public const int MostAiCards = 2;

    public readonly record struct Card(string Id, Guid Author, bool WasAi);

    /// <param name="Cards">The cards the player picked (never their own).</param>
    /// <param name="Speed">The share of the round's value each right one pays (see <see cref="CardScoring.Speed"/>).</param>
    public readonly record struct Pick(IReadOnlyCollection<string> Cards, double Speed);

    /// <param name="Value">What a right pick pays at full speed.</param>
    /// <param name="WrongCost">What a wrong pick takes away.</param>
    /// <param name="Least">The share of the value the slowest right pick still pays.</param>
    public readonly record struct Rules(int Value, int WrongCost, double Least);

    /// <param name="Picks">How many players picked each card (every card is listed). In a verdict, only the picks that count for it.</param>
    /// <param name="Seats">What each human earned this round; a seat that earned nothing is not listed.</param>
    /// <param name="Ai">What the AI team earned.</param>
    /// <param name="Spotted">How many players picked an AI's card.</param>
    /// <param name="Found">How many picks were right, and how many there were.</param>
    public sealed record Score(IReadOnlyDictionary<string, int> Picks, IReadOnlyDictionary<Guid, int> Seats, int Ai, int Spotted, (int Right, int All) Found);

    /// <param name="picks">Each human's picks (never their own card, and never a bot's).</param>
    /// <param name="players">How many humans could pick. One who did not missed every AI's card.</param>
    /// <param name="verdict">Whether this is the last round, whose picks are also votes (see <see cref="Votes"/>).</param>
    public static Score Round(IReadOnlyList<Card> cards, IReadOnlyDictionary<Guid, Pick> picks, int players, Rules rules, bool verdict = false)
    {
        Dictionary<string, Card> byId = cards.ToDictionary(c => c.Id);
        Dictionary<string, int> counts = cards.ToDictionary(c => c.Id, _ => 0);
        Dictionary<Guid, int> seats = [];
        int spotted = 0, right = 0, all = 0;
        foreach ((Guid player, Pick pick) in picks)
        {
            int hits = pick.Cards.Count(id => byId[id].WasAi);
            int points = Points(hits, pick.Cards.Count - hits, pick.Speed, rules);
            if (points > 0) seats[player] = points;
            if (hits > 0) spotted++;
            right += hits;
            all += pick.Cards.Count;
            if (verdict && !Votes(cards, player, pick.Cards)) continue;
            foreach (string id in pick.Cards) counts[id]++;
        }

        return new Score(counts, seats, AiAward(cards.Count, cards.Count(c => c.WasAi), players, right, rules), spotted, (right, all));
    }

    /// <summary>What a round pays a player: each right pick by speed, less each wrong one, and never below nothing.</summary>
    public static int Points(int right, int wrong, double speed, Rules rules) =>
        Math.Max(0, right * Tens(rules.Value * speed) - wrong * rules.WrongCost);

    /// <summary>
    /// The share of a right pick's value left for a player who took <paramref name="tookMs"/>: all of it for the first
    /// <paramref name="fullMs"/>, then falling evenly to <paramref name="least"/> when the time is up.
    /// The phones show the same (<c>worthNow</c> in rounds.js).
    /// </summary>
    public static double Speed(double tookMs, double durationMs, double fullMs, double least)
    {
        if (tookMs <= fullMs) return 1;
        if (tookMs >= durationMs) return least;
        return 1 - (1 - least) * (tookMs - fullMs) / (durationMs - fullMs);
    }

    /// <summary>Points come in tens.</summary>
    private static int Tens(double points) => (int)Math.Round(points / 10, MidpointRounding.AwayFromZero) * 10;

    /// <summary>
    /// The AI team's award: the round's value at middling speed, times the share of the AIs' cards the players missed, times
    /// (AI cards / (cards - 2)). A player who picks one card blindly finds AI cards / (cards - 1) of one on average, so this
    /// pays the AI exactly what blind players average, whatever the number of players and AIs. Doing better than chance is what wins a round.
    /// </summary>
    internal static int AiAward(int cards, int aiCards, int players, int right, Rules rules)
    {
        if (players <= 0 || aiCards <= 0) return 0;
        double missed = 1 - right / (double)(players * aiCards);
        double middling = (1 + rules.Least) / 2;
        return (int)Math.Round(rules.Value * middling * missed * aiCards / Math.Max(1, cards - 2), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Whether a player's picks count as votes in the last round. Picking everything says nothing, and since nobody can pick
    /// their own card, a whole room doing it would always put an AI's card on top: so more picks than there can be AIs, or
    /// every card there is (a human's among them), is no vote. It still scores.
    /// </summary>
    public static bool Votes(IReadOnlyList<Card> cards, Guid player, IReadOnlyCollection<string> picks)
    {
        if (picks.Count > MostAiCards) return false;
        bool everything = picks.Count > 1 && picks.Count == cards.Count(c => c.Author != player);
        return !everything || cards.Where(c => picks.Contains(c.Id)).All(c => c.WasAi);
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
