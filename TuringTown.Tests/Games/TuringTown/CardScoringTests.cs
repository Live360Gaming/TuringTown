using TuringTown.Services.Games;
using Card = TuringTown.Services.Games.CardScoring.Card;

namespace TuringTown.Tests;

/// <summary>The points of one Lineup and who the last round accuses, on cards and picks alone.</summary>
public class CardScoringTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), Bot = Guid.NewGuid(), Bot2 = Guid.NewGuid();
    private static readonly Card[] Three = [new("1", A, false), new("2", B, false), new("3", C, false), new("4", Bot, true)];

    private static Dictionary<Guid, string> Picks(params (Guid Player, string Card)[] picks) => picks.ToDictionary(p => p.Player, p => p.Card);

    [Fact]
    public void Spotting_the_ai_and_fooling_someone_are_worth_the_same()
    {
        // A finds the AI; B and C both fall for A's card.
        CardScoring.Score score = CardScoring.Round(Three, Picks((A, "4"), (B, "1"), (C, "1")), players: 3, value: 250);

        Assert.Equal(new Dictionary<Guid, int> { [A] = 750 }, score.Seats);
        Assert.Equal([2, 0, 0, 1], new[] { "1", "2", "3", "4" }.Select(id => score.Picks[id]));
        Assert.Equal(1, score.Spotted);
        // Two of three missed: 250 x 2/3 x (4 - 1) / (3 - 1).
        Assert.Equal(250, score.Ai);
    }

    /// <summary>
    /// When everyone guesses blindly, the AI earns what the humans average: a pick is always worth the round's value to one
    /// human, so the humans average exactly that. Better than chance must be what wins a round.
    /// </summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 2)]
    [InlineData(8, 2)]
    public void Blind_guessing_is_a_draw_between_the_sides(int humans, int bots)
    {
        const int value = 250;
        int cards = humans + bots;
        // Everyone picks among the cards that are not their own, so this many of them find an AI on average.
        double missed = 1 - bots / (double)(cards - 1);

        // The award is linear in the misses, so the average of the two ends weighted by chance is the expected award.
        double expected = CardScoring.AiAward(cards, humans, humans, 0, value) * missed;
        Assert.InRange(expected, value - 1, value + 1);
        Assert.Equal(0, CardScoring.AiAward(cards, humans, humans, spotted: humans, value));
    }

    [Fact]
    public void Someone_who_did_not_pick_missed_and_pays_nobody()
    {
        CardScoring.Score score = CardScoring.Round(Three, Picks((A, "4")), players: 3, value: 250);
        Assert.Equal(new Dictionary<Guid, int> { [A] = 250 }, score.Seats);
        Assert.Equal(250, score.Ai);

        CardScoring.Score nobody = CardScoring.Round(Three, Picks(), players: 3, value: 250);
        Assert.Empty(nobody.Seats);
        Assert.Equal(375, nobody.Ai);
    }

    [Fact]
    public void Few_human_cards_and_no_players_still_give_a_sensible_award()
    {
        Assert.Equal(125, CardScoring.AiAward(cards: 2, humanCards: 1, players: 2, spotted: 1, value: 250));
        Assert.Equal(0, CardScoring.AiAward(cards: 2, humanCards: 1, players: 0, spotted: 0, value: 250));
    }

    [Fact]
    public void The_most_picked_card_is_accused_and_nobody_when_there_are_no_picks()
    {
        Assert.Equal("4", CardScoring.Accused(Three, Tally(0, 1, 0, 2), _ => 0));
        Assert.Null(CardScoring.Accused(Three, Tally(0, 0, 0, 0), _ => 0));
        Assert.Equal("4", CardScoring.MostPicked(Tally(0, 1, 0, 2)));
        Assert.Null(CardScoring.MostPicked(Tally(0, 1, 0, 1)));
        Assert.Null(CardScoring.MostPicked(Tally(0, 0, 0, 0)));
    }

    [Fact]
    public void An_ai_in_a_tie_is_accused_whatever_happened_before()
    {
        Assert.Equal("4", CardScoring.Accused(Three, Tally(1, 0, 0, 1), id => id == A ? 9 : 0));
        Assert.Equal("4", CardScoring.Accused(Three, Tally(1, 1, 0, 1), _ => 1));
    }

    [Fact]
    public void A_tie_between_humans_goes_to_the_author_picked_most_before_and_to_nobody_when_that_is_a_tie_too()
    {
        Assert.Equal("1", CardScoring.Accused(Three, Tally(1, 1, 0, 0), id => id == A ? 2 : 1));
        // Someone outside the tie does not matter, however often they were picked.
        Assert.Equal("2", CardScoring.Accused(Three, Tally(1, 1, 0, 0), id => id == C ? 9 : id == B ? 1 : 0));
        Assert.Null(CardScoring.Accused(Three, Tally(1, 1, 0, 0), _ => 1));
    }

    [Fact]
    public void A_tie_between_the_ais_alone_accuses_an_ai()
    {
        Card[] cards = [new("1", A, false), new("2", Bot, true), new("3", Bot2, true)];
        string? accused = CardScoring.Accused(cards, new Dictionary<string, int> { ["1"] = 0, ["2"] = 1, ["3"] = 1 }, _ => 0);
        Assert.Contains(accused, new[] { "2", "3" });
    }

    [Fact]
    public void A_tie_that_earlier_picks_narrow_down_to_the_ais_accuses_an_ai()
    {
        Card[] cards = [new("1", A, false), new("2", Bot, true), new("3", Bot2, true)];
        string? accused = CardScoring.Accused(cards, new Dictionary<string, int> { ["1"] = 1, ["2"] = 1, ["3"] = 1 }, id => id == A ? 0 : 2);
        Assert.Contains(accused, new[] { "2", "3" });
    }

    private static Dictionary<string, int> Tally(params int[] picks) => picks.Select((n, i) => (n, i)).ToDictionary(x => (x.i + 1).ToString(), x => x.n);
}
