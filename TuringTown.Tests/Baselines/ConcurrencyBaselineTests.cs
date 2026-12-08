using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// Calls that race. Pinned before commands move onto one shared path: the race must still have exactly one winner,
/// and a submission sent several times at once must still count once.
/// </summary>
public class ConcurrencyBaselineTests
{
    [Fact]
    public async Task When_everyone_buzzes_at_once_exactly_one_buzz_wins()
    {
        ShoutOutHarness h = new(4);
        await h.ToFirstQuestionAsync();
        await h.ToBuzzOpenAsync();

        string?[] answers = await Task.WhenAll(h.Humans.Select(p => Task.Run(() => h.Engine.Buzz(p.Id))));

        Assert.Single(answers, a => a is null);
        Assert.All(answers.Where(a => a is not null), a => Assert.Equal("Someone beat you to it!", a));
        await h.ToAsync(ShoutOutStages.Buzzed);
    }

    [Fact]
    public async Task A_form_sent_many_times_at_once_counts_once()
    {
        Harness h = new(3);
        Assert.Null(h.Engine.TutorialDone());
        await h.ToAsync(TuringTownStages.Onboarding);
        long stageSeq = h.Room.StageSeq;
        Player first = h.Humans[0];

        string?[] answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => h.Engine.SubmitOnboardingAsync(first.Id, h.Answers()))));
        await h.SettleAsync();

        Assert.All(answers, Assert.Null);
        // Still the form: two other humans have not answered.
        Assert.Equal(TuringTownStages.Onboarding, h.Stage);
        Assert.Equal(stageSeq, h.Room.StageSeq);
        // Only this one human (and the bots) counted as done.
        int bots = h.BotIds.Count();
        ProgressInfo? progress = h.Room.Snapshot().Progress;
        Assert.NotNull(progress);
        Assert.InRange(progress!.Value.Done, 1, 1 + bots);
        Assert.True(h.Engine.YourTurn(first.Id, stageSeq)?.Submitted);
    }
}
