using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The night's Saboteur in Turing Town: a human playing for the AI, who earns the AI points when the room takes their card
/// for the AI's. The night picks and tells them (see <see cref="SaboteurTests"/>); Turing Town only scores it, and its
/// Results never name them.
/// </summary>
public class TuringTownSaboteurTests
{
    private static (Harness H, Player Saboteur) Game()
    {
        Harness h = new(humans: 3);
        Assert.True(h.Room.AssignSaboteur(h.Humans[0].Id));
        return (h, h.Humans[0]);
    }

    [Fact]
    public async Task Turing_town_tells_nobody_and_its_results_never_name_the_saboteur()
    {
        (Harness h, Player saboteur) = Game();
        await h.FinishAsync(() => h.FrameAsync(saboteur));

        Assert.Empty(h.Secrets); // the night tells the Saboteur, once
        Assert.DoesNotContain(h.Results().Roles, r => r.Saboteur);
        Assert.False(h.Results().Rounds.SelectMany(r => r.Cards).First(c => c.PlayerId == saboteur.Id).WasAi);
        lock (h.Messages)
            Assert.All(h.Messages, m => Assert.DoesNotContain("\"saboteur\":true", m.Json, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Being_suspected_pays_once_and_being_accused_pays_more_and_loses_the_game_for_the_humans()
    {
        (Harness h, Player saboteur) = Game();
        await h.FinishAsync(() => h.FrameAsync(saboteur));

        Assert.Equal("Bots", h.Results().Winner);
        Assert.Equal(h.Options.SaboteurSuspectPoints + h.Options.SaboteurEliminatedPoints, h.Engine.Points.Saboteur);
        // The Saboteur's own seat scores like anyone's, so the standings give nothing away.
        Assert.True(h.Engine.Points.Seats[saboteur.Id] > 0);
    }

    [Fact]
    public async Task A_saboteur_nobody_suspects_and_a_human_who_is_no_saboteur_earn_the_ai_nothing_extra()
    {
        (Harness h, Player _) = Game();
        await h.FinishAsync(h.SpotAsync);
        Assert.Equal(0, h.Engine.Points.Saboteur);

        Harness none = new(humans: 3);
        await none.FinishAsync(() => none.FrameAsync(none.Humans[0]));
        Assert.Equal(0, none.Engine.Points.Saboteur);
    }
}
