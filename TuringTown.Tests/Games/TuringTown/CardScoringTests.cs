using TuringTown.Services.Games;
using Card = TuringTown.Services.Games.CardScoring.Card;
using Pick = TuringTown.Services.Games.CardScoring.Pick;

namespace TuringTown.Tests;

/// <summary>The points of one Lineup and who the last round accuses, on cards and picks alone.</summary>
public class CardScoringTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), Bot = Guid.NewGuid(), Bot2 = Guid.NewGuid();
    private static readonly Card[] Three = [new("1", A, false), new("2", B, false), new("3", C, false), new("4", Bot, true)];

    private static readonly CardScoring.Rules Rules = new(Value: 250, WrongCost: 125, Least: 0.2);

    private static Dictionary<Guid, Pick> Picks(params (Guid Player, string Cards, double Speed)[] picks) =>
        picks.ToDictionary(p => p.Player, p => new Pick(p.Cards.Select(c => c.ToString()).ToArray(), p.Speed));

    [Fact]
    public void A_right_pick_pays_by_speed_a_wrong_one_costs_a_fixed_part_and_being_picked_pays_nothing()
    {
        // A finds the AI at once, B late and with a wrong one beside it; C falls for A's card.
        CardScoring.Score score = CardScoring.Round(Three, Picks((A, "4", 1), (B, "41", 0.7), (C, "1", 1)), players: 3, Rules);

        // 0.7 of 250 is 175, which goes up to 180; less 125. C's round is not below nothing.
        Assert.Equal(new Dictionary<Guid, int> { [A] = 250, [B] = 55 }, score.Seats);
        Assert.Equal([2, 0, 0, 2], new[] { "1", "2", "3", "4" }.Select(id => score.Picks[id]));
        Assert.Equal((2, (2, 4)), (score.Spotted, score.Found));
        // One of three missed: 250 x 0.6 x 1/3 x 1 / (4 - 2).
        Assert.Equal(25, score.Ai);
    }

    [Fact]
    public void Both_ais_pay()
    {
        Card[] cards = [new("1", A, false), new("2", B, false), new("3", Bot, true), new("4", Bot2, true)];
        CardScoring.Score score = CardScoring.Round(cards, Picks((A, "34", 1), (B, "3", 1)), players: 2, Rules);
        Assert.Equal(new Dictionary<Guid, int> { [A] = 500, [B] = 250 }, score.Seats);
        // One of four finds missed: 250 x 0.6 x 1/4 x 2 / (4 - 2), rounded.
        Assert.Equal(38, score.Ai);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5000, 1)]
    [InlineData(37_500, 0.6)]
    [InlineData(70_000, 0.2)]
    [InlineData(99_000, 0.2)]
    public void The_value_holds_for_the_grace_and_then_falls_evenly_to_the_least(double tookMs, double share) =>
        Assert.Equal(share, CardScoring.Speed(tookMs, durationMs: 70_000, fullMs: 5000, least: 0.2), 6);

    /// <summary>
    /// When everyone taps one card blindly, at middling speed, the AI earns what the humans average. Better than chance (or
    /// faster) must be what wins a round.
    /// </summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    [InlineData(4, 2)]
    public void Blind_guessing_is_a_draw_between_the_sides(int humans, int ais)
    {
        int cards = humans + ais;
        double finds = ais / (double)(cards - 1);
        double human = finds * Rules.Value * (1 + Rules.Least) / 2;

        // The award is linear in the misses: every player finds this share of the AIs' cards on average.
        double ai = CardScoring.AiAward(cards, ais, humans, right: 0, Rules) * (1 - finds / ais);
        Assert.InRange(ai, human - 1, human + 1);
        Assert.Equal(0, CardScoring.AiAward(cards, ais, humans, right: humans * ais, Rules));
    }

    /// <summary>
    /// Tapping every card at once must not beat a player who thinks for a while and marks what they suspect. How well the AI
    /// hides is the unknown, so this player only finds it a bit better than chance.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Tapping_everything_does_not_beat_honest_play(int humans)
    {
        Random random = new(7);
        CardScoring.Rules rules = new TuringTownOptions().RulesOf(1, humans);
        double honest = 0, everything = 0;
        for (int i = 0; i < 40_000; i++)
        {
            int ais = 1 + random.Next(2), others = humans - 1;
            // An AI's card looks a little more like one than a human's does: 1 against noise of 1.
            bool[] wasAi = [.. Enumerable.Repeat(true, ais), .. Enumerable.Repeat(false, others)];
            double[] looks = wasAi.Select(ai => (ai ? 1 : 0) + Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble())).ToArray();
            int best = Array.IndexOf(looks, looks.Max());
            bool[] marked = looks.Select((l, n) => n == best || l > 1.3).ToArray();
            int right = marked.Where((m, n) => m && wasAi[n]).Count(), wrong = marked.Count(m => m) - right;
            honest += CardScoring.Points(right, wrong, CardScoring.Speed(25_000, 70_000, 5000, rules.Least), rules);
            everything += CardScoring.Points(ais, others, 1, rules);
        }
        Assert.True(honest > everything, $"{humans} humans: honest play {honest / 40_000:0}, everything {everything / 40_000:0}");
    }

    [Fact]
    public void Someone_who_did_not_pick_missed_and_no_players_give_no_award()
    {
        CardScoring.Score nobody = CardScoring.Round(Three, Picks(), players: 3, Rules);
        Assert.Empty(nobody.Seats);
        Assert.Equal(75, nobody.Ai);
        Assert.Equal(0, CardScoring.AiAward(cards: 2, aiCards: 1, players: 0, right: 0, Rules));
        Assert.Equal(75, CardScoring.AiAward(cards: 2, aiCards: 1, players: 2, right: 1, Rules));
    }

    /// <summary>
    /// Nobody can pick their own card, so if everyone picked everything the AI's cards would always lead. In the last round
    /// that would be a sure win, so such picks score and are no votes.
    /// </summary>
    [Fact]
    public void In_the_last_round_picking_everything_is_no_vote()
    {
        Dictionary<Guid, Pick> all = Picks((A, "234", 1), (B, "134", 1), (C, "124", 1));
        Assert.Equal("4", CardScoring.MostPicked(CardScoring.Round(Three, all, 3, Rules).Picks));
        CardScoring.Score last = CardScoring.Round(Three, all, 3, Rules, verdict: true);
        Assert.All(last.Picks.Values, n => Assert.Equal(0, n));
        Assert.Equal(3, last.Spotted);

        Assert.True(CardScoring.Votes(Three, A, ["2", "4"]));
        Assert.False(CardScoring.Votes(Three, A, ["2", "3", "4"]));
        // With two humans and one AI, two cards are everything, unless both are an AI's.
        Card[] small = [new("1", A, false), new("2", B, false), new("3", Bot, true)];
        Assert.False(CardScoring.Votes(small, A, ["2", "3"]));
        Assert.True(CardScoring.Votes(small, A, ["3"]));
        Assert.True(CardScoring.Votes([new("1", A, false), new("2", Bot, true), new("3", Bot2, true)], A, ["2", "3"]));
        Assert.True(CardScoring.Votes([new("1", A, false), new("2", Bot, true)], A, ["2"]));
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
