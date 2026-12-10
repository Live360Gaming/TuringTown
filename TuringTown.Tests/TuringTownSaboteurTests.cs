using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The night's Saboteur in Turing Town: a human playing for the AI, who earns the AI points by being suspected and
/// voted out. The night picks and tells them (see <see cref="SaboteurTests"/>); Turing Town only scores it, and its
/// Results never name them.
/// </summary>
public class TuringTownSaboteurTests
{
    private static async Task<(Harness H, Player Saboteur)> GameAsync(int humans)
    {
        Harness h = new(humans, o => o.RapidFireSeconds = 30);
        Player saboteur = h.Humans[0];
        Assert.True(h.Room.AssignSaboteur(saboteur.Id));
        await h.ThroughOnboardingAsync();
        return (h, saboteur);
    }

    [Fact]
    public async Task Turing_town_tells_nobody_and_its_results_never_name_the_saboteur()
    {
        (Harness h, Player _) = await GameAsync(humans: 3);
        Assert.Empty(h.Secrets); // the night tells the Saboteur, once

        await h.ToAsync(TuringTownStages.Results);
        Assert.DoesNotContain(h.Results().Roles, r => r.Saboteur);
        Assert.All(h.Messages, m => Assert.DoesNotContain("\"saboteur\":true", m.Json, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Being_suspected_and_voted_out_earns_the_ai_points_and_loses_the_game_for_the_humans()
    {
        (Harness h, Player saboteur) = await GameAsync(humans: 3);
        Player[] others = h.Humans.Where(p => p.Id != saboteur.Id).ToArray();

        await h.ToAsync(TuringTownStages.Voting, 1);
        foreach (Player p in others) await h.VoteAsync(p, saboteur.Id);
        await h.VoteAsync(saboteur, h.BotId);
        await h.UntilAsync(() => h.Engine.SaboteurPoints == h.Options.SaboteurSuspectPoints, "the suspicion points");

        await h.UntilAsync(() => h.Stage == TuringTownStages.Voting && h.Room.State.Round > 1, "the final vote");
        foreach (Player p in others) await h.VoteAsync(p, saboteur.Id);
        await h.VoteAsync(saboteur, h.BotId);
        await h.ToAsync(TuringTownStages.Results);

        Assert.Equal("Bots", h.Results().Winner);
        Assert.Equal(h.Options.SaboteurSuspectPoints + h.Options.SaboteurEliminatedPoints, h.Engine.SaboteurPoints);
        // The rounds' value goes to the AI team too: the top suspect was a human.
        Assert.Equal(0, h.Engine.RoundPointTotals.Humans);
    }

    [Fact]
    public async Task Without_a_saboteur_a_human_voted_out_earns_nothing_extra()
    {
        Harness h = new(3, o => o.RapidFireSeconds = 30);
        await h.ThroughOnboardingAsync();
        Player target = h.Humans[0];
        Player[] others = h.Humans.Skip(1).ToArray();

        await h.ToAsync(TuringTownStages.Voting, 1);
        foreach (Player p in others) await h.VoteAsync(p, target.Id);
        await h.VoteAsync(target, h.BotId);
        await h.UntilAsync(() => h.Stage == TuringTownStages.Voting && h.Room.State.Round > 1, "the final vote");
        foreach (Player p in others) await h.VoteAsync(p, target.Id);
        await h.VoteAsync(target, h.BotId);
        await h.ToAsync(TuringTownStages.Results);

        Assert.Equal(0, h.Engine.SaboteurPoints);
    }
}
