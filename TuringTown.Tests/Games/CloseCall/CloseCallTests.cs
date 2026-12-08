using System.Text.Json;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Games.CloseCall;

/// <summary>
/// Close Call's own rules: how a question is scored, how bots guess, and a whole game on the app's settings. The rules
/// every game keeps (secrecy, pause, cancel, any order in a night) come from the shared contract tests.
/// </summary>
public class CloseCallTests
{
    private static readonly CloseCallOptions Defaults = new();

    [Fact]
    public void The_closest_guesses_score_equal_ones_share_a_place_and_an_exact_one_earns_a_bonus()
    {
        Guid ann = Guid.NewGuid(), bob = Guid.NewGuid(), cat = Guid.NewGuid(), dan = Guid.NewGuid(), eve = Guid.NewGuid();
        CloseCallGuess[] scored = CloseCallEngine.Score(100,
            [(ann, "Ann", 90), (bob, "Bob", 110), (cat, "Cat", 100), (dan, "Dan", null), (eve, "Eve", 150)], Defaults);

        // Cat is exact (first plus the bonus); Ann and Bob are both 10 off and share second; Eve is fourth, as the place
        // after a tie is skipped; Dan did not guess and comes last.
        Assert.Equal([cat, ann, bob, eve, dan], scored.Select(g => g.PlayerId));
        Assert.Equal([500, 200, 200, 0, 0], scored.Select(g => g.Points));
        Assert.Equal([0, 10, 10, 50], scored.Take(4).Select(g => g.Off!.Value));
        Assert.Null(scored[^1].Value);
    }

    [Fact]
    public void Nobody_guessing_scores_nobody()
    {
        CloseCallGuess[] scored = CloseCallEngine.Score(7, [(Guid.NewGuid(), "Ann", null), (Guid.NewGuid(), "Bob", null)], Defaults);
        Assert.All(scored, g => Assert.Equal(0, g.Points));
    }

    [Fact]
    public void Bots_guess_around_the_answer_and_round_like_a_person()
    {
        Random seeded = new(7);
        TestRandom dice = new(seeded.NextDouble);
        double[] guesses = Enumerable.Range(0, 2000).Select(_ => CloseCallEngine.BotGuess(8849, Defaults.BotSpread, dice)).ToArray();

        Assert.All(guesses, g => Assert.Equal(Math.Round(g), g));
        double median = guesses.Order().ElementAt(guesses.Length / 2);
        Assert.InRange(median, 8849 * 0.9, 8849 * 1.1);
        // About two in three within e^±spread of the answer: close, but not a lookup.
        double near = guesses.Count(g => g >= 8849 * Math.Exp(-Defaults.BotSpread) && g <= 8849 * Math.Exp(Defaults.BotSpread)) / (double)guesses.Length;
        Assert.InRange(near, 0.6, 0.76);

        double decimals = CloseCallEngine.BotGuess(42.195, Defaults.BotSpread, dice);
        Assert.Equal(Math.Round(decimals, 1), decimals);
    }

    [Fact]
    public async Task A_game_asks_guesses_shows_the_spread_ends_on_the_podium_and_awards_the_closest()
    {
        await using GameModuleContractTests.ContractRun run = new(CloseCallModule.Id, humans: 2);
        CloseCallEngine engine = (CloseCallEngine)run.Engine;
        Guid close = run.Humans[0].Id, far = run.Humans[1].Id;
        long guessedIn = -1, checkedIn = -1;

        await run.UntilAsync(() => run.Outcome.IsCompleted, "the end of the game", async () =>
        {
            long seq = run.Room.StageSeq;
            if (run.Room.State.Stage == CloseCallStages.Guess && seq != guessedIn)
            {
                guessedIn = seq;
                CloseCallGuessData data = (CloseCallGuessData)run.Room.State.Data!;
                double answer = CloseCallQuestions.All.Single(q => q.Text == data.Question).Answer;
                Assert.Equal("Type a number.", await engine.GuessAsync(close, double.NaN));
                Assert.Equal("That number is too big.", await engine.GuessAsync(close, 1e13));
                Assert.Null(await engine.GuessAsync(close, answer + 1));
                Assert.Null(await engine.GuessAsync(close, answer)); // changed: the latest guess counts
                Assert.Null(await engine.GuessAsync(far, answer * 1000 + 1000));
                Assert.Equal("Unknown player.", await engine.GuessAsync(run.Seats.First(s => s.IsBot).Id, answer));
            }
            else if (run.Room.State.Stage == CloseCallStages.Spread && seq != checkedIn)
            {
                checkedIn = seq;
                Assert.Equal("Guessing is closed.", await engine.GuessAsync(close, 1));
            }
        });

        GameResult result = await run.Outcome;
        Assert.True(result.Completed);
        // Exact every time: first place (shared with any bot that was exact too) plus the bonus, five times.
        Assert.Equal(5 * (Defaults.FirstPoints + Defaults.ExactBonus), result.Awards.Single(a => a.Recipient == new AwardRecipient.Seat(close)).Points);
        Assert.Equal(run.Seats.Count, result.Awards.Count);

        string[] stages = run.Broadcasts.States.Where(s => s.GameId == CloseCallModule.Id).Select(s => s.Stage).ToArray();
        Assert.Equal([CloseCallStages.Guess, CloseCallStages.Podium, CloseCallStages.Spread], stages.Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(5, stages.Where((s, i) => s == CloseCallStages.Guess && (i == 0 || stages[i - 1] != s)).Count());
        Assert.Equal(CloseCallStages.Podium, stages[^1]);
    }

    [Fact]
    public async Task A_guess_comes_through_Act_with_its_number()
    {
        await using GameModuleContractTests.ContractRun run = new(CloseCallModule.Id, humans: 2);
        await run.UntilAsync(() => run.Room.State.Stage == CloseCallStages.Guess, "the first question");
        GameActionRouter router = new(null!);

        ActResult ok = await router.DispatchAsync(run.Room, run.Engine, GameActor.Player(run.Humans[0].Id),
            new ActRequest(CloseCallModule.Id, run.Room.StageSeq, CloseCallActions.Guess, JsonSerializer.SerializeToElement(new { value = 12.5 })),
            CancellationToken.None);
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal("12.5", ((IKnowsYourTurn)run.Engine).YourTurn(run.Humans[0].Id, run.Room.StageSeq)?.Choice);

        ActResult bad = await router.DispatchAsync(run.Room, run.Engine, GameActor.Player(run.Humans[0].Id),
            new ActRequest(CloseCallModule.Id, run.Room.StageSeq, CloseCallActions.Guess, JsonSerializer.SerializeToElement(new { value = "lots" })),
            CancellationToken.None);
        Assert.Equal(ActError.Invalid, bad.Code);
    }
}
