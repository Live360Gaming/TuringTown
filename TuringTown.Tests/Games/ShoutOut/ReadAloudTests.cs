using TuringTown.Models;
using TuringTown.Services.Games;
using TuringTown.Services.Speech;

namespace TuringTown.Tests;

/// <summary>Reads every question in <paramref name="ms"/>, or never answers when <paramref name="ms"/> is null.</summary>
internal sealed class FakeSpeech(int? ms) : ISpeechSynthesizer
{
    public List<string> Read { get; } = [];

    public async Task<SpeechClip?> SpeakAsync(string text, CancellationToken ct)
    {
        lock (Read) Read.Add(text);
        if (ms is null) await Task.Delay(Timeout.Infinite, ct);
        return new SpeechClip($"clip{Read.Count}", ms ?? 0);
    }
}

public class ReadAloudTests
{
    [Fact]
    public async Task A_question_read_aloud_opens_for_buzzing_once_the_reading_ends_and_the_clip_is_sent_once()
    {
        FakeSpeech speech = new(6000);
        ShoutOutHarness h = new(humans: 2, speech: speech);
        await h.ToFirstQuestionAsync();

        GameState first = h.States.First(s => s.Stage == ShoutOutStages.Question);
        TriviaQuestionData q = (TriviaQuestionData)first.Data!;
        Assert.Equal("clip1", q.Speech);
        // The fake clock may have run on a little since the question went up, more so on a busy machine. Unread, it would open
        // after ReadSeconds (3 s at most).
        Assert.InRange(q.BuzzOpensAtUtcMs - h.Time.GetUtcNow().ToUnixTimeMilliseconds(), 3500, 6250 + h.Options.AfterReadingMs);
        // The next question is already being read while this one plays.
        Assert.Equal(2, speech.Read.Count);

        await h.ToBuzzOpenAsync();
        Assert.Null(h.Engine.Buzz(h.Humans[0].Id));
        await h.ToAsync(ShoutOutStages.Buzzed);
        Assert.Null(h.Question.Speech);
    }

    [Fact]
    public async Task A_clip_that_is_not_ready_in_time_is_skipped_and_the_question_goes_up_unread()
    {
        ShoutOutHarness h = new(humans: 2, speech: new FakeSpeech(null));
        await h.ToFirstQuestionAsync();
        Assert.Null(h.Question.Speech);
    }

    [Fact]
    public void The_reading_time_follows_the_clip_within_the_limits()
    {
        ShoutOutOptions opt = new() { ReadSeconds = 3, MaxReadSeconds = 12, AfterReadingMs = 400 };
        Assert.Equal(TimeSpan.FromSeconds(3), ShoutOutEngine.ReadTime(null, opt));
        Assert.Equal(TimeSpan.FromMilliseconds(6400), ShoutOutEngine.ReadTime(new SpeechClip("a", 6000), opt));
        Assert.Equal(TimeSpan.FromSeconds(3), ShoutOutEngine.ReadTime(new SpeechClip("a", 500), opt));
        Assert.Equal(TimeSpan.FromSeconds(12), ShoutOutEngine.ReadTime(new SpeechClip("a", 30000), opt));
    }
}
