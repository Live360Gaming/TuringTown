using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Services.Storage;

namespace TuringTown.Tests;

/// <summary>Content written before a game starts (<see cref="IPreparesContent"/>), how long a game waits for it, and what the log says of it.</summary>
public class PreparedContentTests
{
    private sealed class CountingHost : IShowHost
    {
        public int Plans;
        public TaskCompletionSource<IReadOnlyList<string>> Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }

        public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Plans);
            Token = ct;
            return Written.Task.WaitAsync(ct);
        }

        public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class ListLog : ILogger
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            lock (Lines) Lines.Add((level, format(state, ex)));
        }
    }

    private static readonly string[] Prompts = ["What do you hide in a drawer?", "Name a sound you hate", "Finish this: I never told them", "What broke last?"];

    private static (Room Room, Player[] Humans, TuringTownEngine Engine, FakeTimeProvider Time, TestBroadcaster Sent) Town(IShowHost host, NightContext night, ILogger? logger = null)
    {
        Room room = TestRooms.ReadyLobby(3, out Player[] humans);
        Assert.Equal(RoomStartError.None, room.TryStart(TestSeats.BotCountFor));
        FakeTimeProvider time = new();
        TestBroadcaster sent = new();
        TuringTownEngine engine = new(room, new TestAgent(), host, new InMemoryGameArchive(), new AllowAllContentFilter(), sent, time,
            new TuringTownOptions { TutorialMaxSeconds = 1 }, logger ?? NullLogger.Instance, night);
        return (room, humans, engine, time, sent);
    }

    private static async Task UntilWritingAsync(Room room, FakeTimeProvider time)
    {
        for (int i = 0; i < 2000 && room.State.Stage != TuringTownStages.Writing; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(2);
        }
        Assert.Equal(TuringTownStages.Writing, room.State.Stage);
    }

    [Fact]
    public async Task Prompts_written_early_are_the_ones_played_and_are_asked_for_once()
    {
        CountingHost host = new();
        ListLog log = new();
        var (room, _, engine, time, _) = Town(host, new NightContext { UsesAi = true }, log);
        engine.Prepare();
        engine.Prepare();
        Assert.Equal(1, host.Plans);
        host.Written.SetResult(Prompts);

        Task<GameResult> game = Task.Run(engine.PlayAsync);
        await UntilWritingAsync(room, time);
        Assert.Contains(((TownWritingData)room.State.Data!).Prompt, Prompts);
        Assert.Equal(1, host.Plans);
        lock (log.Lines) Assert.Contains(log.Lines, l => l.Level == LogLevel.Information && l.Text.EndsWith("Turing Town prompts: AI-written (4 for 4)"));
        engine.Cancel();
        await game;
        engine.Dispose();
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 9)]
    public async Task A_night_with_the_real_AI_waits_longer_for_it_and_then_plays_on(bool usesAi, int seconds)
    {
        FakeTimeProvider time = new();
        GameClock clock = new(time, CancellationToken.None);
        Task<bool> ready = clock.ContentReadyAsync(new TaskCompletionSource().Task, new NightContext { UsesAi = usesAi });
        time.Advance(TimeSpan.FromSeconds(seconds - 0.5));
        await Task.Delay(50);
        Assert.False(ready.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await ready.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Dropping_a_prepared_game_stops_what_it_was_writing()
    {
        CountingHost host = new();
        var (_, _, engine, _, _) = Town(host, new NightContext { UsesAi = true });
        engine.Prepare();
        engine.Cancel();
        engine.Dispose();
        Assert.True(host.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData(false, true, 4, "built-in (this night runs on the offline AI")]
    [InlineData(true, false, 0, "built-in for now")]
    [InlineData(true, true, 0, "built-in (the AI failed")]
    [InlineData(true, true, 3, "AI-written (3 for 4, the rest built-in)")]
    [InlineData(true, true, 4, "AI-written (4 for 4)")]
    public void The_log_says_who_wrote_the_content_and_why(bool usesAi, bool ready, int ai, string expected) =>
        Assert.StartsWith(expected, ContentLog.Describe(new NightContext { UsesAi = usesAi }, ready, ai, 4));
}
