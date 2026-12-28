using System.Text.Json;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>The two things a Lineup turns on: how long a player took to lock in, and that nobody is told how many AIs there are.</summary>
public class SpeedAndCountTests
{
    // ---------------------------------------------------------------- one or two

    [Fact]
    public void A_game_has_rounds_with_one_ai_and_rounds_with_two_in_no_fixed_order()
    {
        CryptoRandomSource random = new();
        int[][] plans = Enumerable.Range(0, 200).Select(_ => TuringTownEngine.PlanAiCards(4, 50, random)).ToArray();
        Assert.All(plans, p => Assert.Equal([1, 2], p.Distinct().Order()));
        for (int round = 0; round < 4; round++) Assert.Equal(2, plans.Select(p => p[round]).Distinct().Count());

        Assert.Equal([1, 1, 1], TuringTownEngine.PlanAiCards(3, 0, random));
        Assert.Equal([2, 2, 2], TuringTownEngine.PlanAiCards(3, 100, random));
    }

    /// <summary>
    /// Until the Reveal no message differs between a round with one AI and one with two, but for the number of cards on the
    /// table: the same fields, the same totals, and the count goes to all of them either way.
    /// </summary>
    [Fact]
    public async Task Nothing_sent_before_the_reveal_tells_one_ai_from_two()
    {
        List<string[]> shapes = [];
        foreach (int percent in new[] { 0, 100 })
        {
            Harness h = new(humans: 3, o => o.TwoAiRoundPercent = percent);
            await h.ToLineupAsync();
            Assert.Equal(percent == 0 ? 1 : 2, h.AiCards.Length);
            Assert.Equal(percent == 0 ? 4 : 5, h.Lineup.Cards.Count);
            await h.SpotAsync();
            await h.RevealAsync(1);

            lock (h.Messages)
            {
                Harness.Sent[] before = h.Messages.TakeWhile(m => m.StageAtSend != TuringTownStages.Reveal).ToArray();
                Assert.All(before.Where(m => m.Kind == "progress"), m => Assert.Equal(5, JsonDocument.Parse(m.Json).RootElement.GetProperty("total").GetInt32()));
                Assert.Contains(before, m => m.Kind == "progress" && JsonDocument.Parse(m.Json).RootElement.GetProperty("done").GetInt32() == 5);
                shapes.Add(before.Where(m => m.Kind == "state" && m.StageAtSend == TuringTownStages.Lineup)
                    .SelectMany(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("data").EnumerateObject())
                    .Where(p => p.Name is not ("prompt" or "cards")).Select(p => p.ToString()).ToArray());
            }
        }
        Assert.Equal(shapes[0], shapes[1]);
    }

    [Fact]
    public async Task Finding_both_ais_pays_twice()
    {
        Harness h = new(humans: 3, o => o.TwoAiRoundPercent = 100);
        await h.ToLineupAsync();
        string[] ais = h.AiCards;
        await h.PickAsync(h.Humans[0], ais);
        await h.PickAsync(h.Humans[1], ais[0]);
        await h.PickAsync(h.Humans[2], ais[1], h.CardOf(h.Humans[0]));
        LineupRevealData reveal = await h.RevealAsync(1);

        Assert.Equal(2, reveal.Cards.Count(c => c.WasAi));
        Assert.Equal(3, reveal.Spotted);
        Assert.Equal([500, 250, 125], h.Humans.Select(p => h.Engine.Points.Seats.GetValueOrDefault(p.Id)));
    }

    // ---------------------------------------------------------------- the clock

    private static async Task<DateTimeOffset> OpenAsync(Harness h)
    {
        await h.ToLineupAsync();
        return h.Time.GetUtcNow();
    }

    private static Task WaitAsync(Harness h, DateTimeOffset from, double seconds) =>
        h.UntilAsync(() => (h.Time.GetUtcNow() - from).TotalSeconds >= seconds, $"{seconds} s in");

    [Fact]
    public async Task The_quicker_of_two_right_players_scores_more_and_the_tv_hears_the_time_but_not_whose()
    {
        Harness h = new(humans: 3, o => o.LineupSeconds = 105);
        DateTimeOffset opened = await OpenAsync(h);
        string ai = h.AiCards[0];
        // The quickest of all is wrong, so it is not the quickest catch.
        await h.PickAsync(h.Humans[2], h.CardOf(h.Humans[0]));
        await WaitAsync(h, opened, 30);
        await h.PickAsync(h.Humans[0], ai);
        await WaitAsync(h, opened, 80);
        await h.PickAsync(h.Humans[1], ai);
        LineupRevealData reveal = await h.RevealAsync(1);

        YourTurn[] yours = h.Humans.Select(p => h.Engine.YourTurn(p.Id, h.Room.StageSeq)!).ToArray();
        // From 5 s to 105 s it falls from all to a fifth: at 30 s 0.8 of it is left, and at 80 s 0.4.
        Assert.InRange(yours[0].Points!.Value, 190, 200);
        Assert.InRange(yours[1].Points!.Value, 90, 100);
        Assert.Equal(0, yours[2].Points);
        Assert.InRange(yours[0].TookMs!.Value, 30_000, 32_000);
        Assert.Equal(yours[0].TookMs, reveal.FastestMs);
        Assert.Equal([1, 2, 3], yours.Select(y => y.Place!.Value));
    }

    [Fact]
    public async Task A_pause_does_not_count()
    {
        Harness h = new(humans: 2, o => o.LineupSeconds = 105);
        await h.ToLineupAsync();
        Assert.Null(await h.Engine.SetPausedAsync(true));
        for (int i = 0; i < 60; i++) h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.SettleAsync();
        Assert.Null(await h.Engine.SetPausedAsync(false));
        await h.PickAsync(h.Humans[0], h.AiCards[0]);

        Assert.InRange(h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!.TookMs!.Value, 0, h.Options.FullPointsMs);
    }

    [Fact]
    public async Task Marks_never_locked_in_count_at_the_deadline_for_the_least()
    {
        Harness h = new(humans: 3);
        await h.ToLineupAsync();
        string ai = h.AiCards[0];
        Assert.Null(await h.Engine.PickAsync(h.Humans[0].Id, [ai]));
        // Marked and taken back: that is no pick.
        Assert.Null(await h.Engine.PickAsync(h.Humans[1].Id, [ai]));
        Assert.Null(await h.Engine.PickAsync(h.Humans[1].Id, []));
        LineupRevealData reveal = await h.RevealAsync(1);

        Assert.Equal((1, 3), (reveal.Spotted, reveal.Players));
        Assert.Null(reveal.FastestMs);
        YourTurn yours = h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!;
        Assert.Equal((50, null), (yours.Points, yours.TookMs));
        Assert.Equal(0, h.Engine.YourTurn(h.Humans[1].Id, h.Room.StageSeq)!.Points);
    }

    [Fact]
    public async Task The_phones_are_told_how_the_value_falls()
    {
        Harness h = new(humans: 3);
        await h.ToLineupAsync();
        Assert.Equal(new LineupScoring(DurationMs: 10_000, FullMs: 5000, Least: 50, WrongCost: 125), h.Lineup.Scoring);

        Harness two = new(humans: 2);
        await two.ToLineupAsync();
        Assert.Equal(250, two.Lineup.Scoring.WrongCost);
    }

    [Fact]
    public async Task A_room_that_picks_everything_in_the_last_round_does_not_win_by_it()
    {
        Harness h = new(humans: 3);
        await h.ToLineupAsync(h.Options.Rounds, h.SpotAsync);
        foreach (Player p in h.Humans) await h.PickAsync(p, h.Lineup.Cards.Select(c => c.Id).Where(id => id != h.CardOf(p)).ToArray());
        await h.ToAsync(TuringTownStages.Results);
        await h.SettleAsync();
        Assert.Equal("Bots", h.Results().Winner);
    }
}
