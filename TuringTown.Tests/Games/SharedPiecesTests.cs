using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The pieces every game shares, on their own: the stage signal and the stage runner, a bot's pause, the per-seat
/// counts, who is connected, @mentions and the batch content check.
/// </summary>
public class SharedPiecesTests
{
    // ---------------------------------------------------------------- StageSignal

    [Fact]
    public void A_reset_signal_is_a_new_one_and_completing_the_old_one_does_not_end_the_new_stage()
    {
        StageSignal signal = new();
        TaskCompletionSource first = signal.Current;

        TaskCompletionSource replaced = signal.Reset();
        Assert.Same(first, replaced);
        Assert.NotSame(first, signal.Current);

        first.TrySetResult();
        Assert.False(signal.Task.IsCompleted);
        signal.Current.TrySetResult();
        Assert.True(signal.Task.IsCompleted);
    }

    // ---------------------------------------------------------------- GameClock.RunStageAsync and BotDelay

    [Fact]
    public async Task A_stage_starts_the_work_then_ends_on_the_signal_and_stops_the_work()
    {
        GameClock clock = new(new FakeTimeProvider(), CancellationToken.None);
        TaskCompletionSource done = GameClock.NewSignal();
        List<string> order = [];
        CancellationToken workToken = default;

        Task stage = clock.RunStageAsync(TimeSpan.FromMinutes(5), done.Task, token =>
        {
            order.Add("start");
            workToken = token;
            return [Task.Delay(Timeout.Infinite, token).ContinueWith(_ => order.Add("work stopped"), TaskScheduler.Default)];
        });

        Assert.False(stage.IsCompleted);
        Assert.False(workToken.IsCancellationRequested);
        done.TrySetResult();
        await stage.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(workToken.IsCancellationRequested);
        Assert.Equal(["start", "work stopped"], order);
    }

    [Fact]
    public async Task A_stage_ends_when_its_time_is_up()
    {
        FakeTimeProvider time = new();
        GameClock clock = new(time, CancellationToken.None);
        Task stage = clock.RunStageAsync(TimeSpan.FromSeconds(30), null, _ => []);

        time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(stage.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        await stage.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_cancelled_game_ends_the_stage_and_stops_its_work_even_one_that_failed()
    {
        using CancellationTokenSource game = new();
        GameClock clock = new(new FakeTimeProvider(), game.Token);
        CancellationToken workToken = default;
        Task stage = clock.RunStageAsync(TimeSpan.FromMinutes(5), null, token =>
        {
            workToken = token;
            return [Task.FromException(new InvalidOperationException("a bot failed"))];
        });

        game.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stage.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(workToken.IsCancellationRequested);
    }

    private sealed class HighRandom : IRandomSource
    {
        public int Next(int maxExclusive) => maxExclusive - 1;
        public int Next(int minInclusive, int maxExclusive) => maxExclusive - 1;
        public double NextDouble() => 0.999;
        public void Shuffle<T>(Span<T> items) { }
    }

    [Theory]
    [InlineData(1000, 5000, 60, 2000, 5000)] // plenty of time: up to the most
    [InlineData(1000, 5000, 4, 2000, 2000)] // a short stage: still acts the margin before the end
    [InlineData(1000, 5000, 2, 2000, 0)] // no room at all: acts at once
    [InlineData(1000, 5000, 4, 3000, 1000)] // a wider margin
    public void A_bots_pause_never_runs_into_the_last_moments_of_the_stage(int minMs, int maxMs, int stageSeconds, int marginMs, int expectedMs)
    {
        TimeSpan pause = GameClock.BotDelay(minMs, maxMs, TimeSpan.FromSeconds(stageSeconds), new HighRandom(), marginMs);
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), pause);
    }

    // ---------------------------------------------------------------- SeatPoints

    private static PlayerSeat Seat(string alias) => new(Guid.NewGuid(), alias, "#fff", "character_01", false, true, true, false, false);

    [Fact]
    public void Points_add_up_per_seat_and_the_standings_list_everyone_most_first()
    {
        PlayerSeat ann = Seat("Ann"), bob = Seat("Bob"), cy = Seat("Cy");
        SeatPoints points = new();
        points.Add(bob.Id, 300);
        points.Add(ann.Id);
        points.Add(bob.Id, -100);

        Assert.Equal(200, points[bob.Id]);
        Assert.Equal(1, points[ann.Id]);
        Assert.Equal(0, points[cy.Id]);
        Assert.Equal(["Bob", "Ann", "Cy"], points.Standings([ann, bob, cy]).Select(s => s.Alias));
        // Only seats with a count are listed, and so only they get an award.
        Assert.Equal(2, points.Count());
        Assert.Equal(2, points.Awards("Points").Length);
    }

    [Fact]
    public void Tied_seats_are_listed_by_alias()
    {
        PlayerSeat zed = Seat("Zed"), amy = Seat("Amy");
        SeatPoints points = new();
        points.Add(zed.Id, 5);
        points.Add(amy.Id, 5);
        Assert.Equal(["Amy", "Zed"], points.Standings([zed, amy]).Select(s => s.Alias));
    }

    // ---------------------------------------------------------------- RoomPresence

    [Fact]
    public void A_seat_is_connected_through_its_newest_connection_only()
    {
        RoomPresence presence = new();
        Guid seat = Guid.NewGuid();
        Assert.False(presence.IsConnected(seat));

        Assert.Null(presence.Connect(seat, "phone"));
        Assert.Equal("phone", presence.ConnectionOf(seat));
        // The same connection again replaces nothing.
        Assert.Null(presence.Connect(seat, "phone"));

        // A second device takes the seat; the first one is named, so it can be told.
        Assert.Equal("phone", presence.Connect(seat, "laptop"));
        Assert.Equal("laptop", presence.ConnectionOf(seat));

        // The old device going away later does not disconnect the seat.
        Assert.False(presence.Disconnect(seat, "phone"));
        Assert.True(presence.IsConnected(seat));
        Assert.Equal(0, presence.DisconnectCount(seat));

        Assert.True(presence.Disconnect(seat, "laptop"));
        Assert.False(presence.IsConnected(seat));
        Assert.Equal(1, presence.DisconnectCount(seat));
    }

    [Fact]
    public void A_forgotten_seat_starts_over()
    {
        RoomPresence presence = new();
        Guid seat = Guid.NewGuid();
        presence.Connect(seat, "phone");
        presence.Disconnect(seat, "phone");

        presence.Forget(seat);
        Assert.Equal(0, presence.DisconnectCount(seat));
        Assert.False(presence.Disconnect(seat, "phone"));
    }

    [Fact]
    public void The_tv_stays_connected_while_any_of_its_connections_is()
    {
        RoomPresence presence = new();
        Assert.False(presence.HostClaimed);

        presence.ClaimHost("tv-1");
        presence.ClaimHost("tv-2");
        Assert.True(presence.HostClaimed);
        Assert.True(presence.ReleaseHost("tv-1"));
        Assert.False(presence.ReleaseHost("tv-2"));
        Assert.False(presence.HostConnected);
        // Claimed stays true: the room has had its TV.
        Assert.True(presence.HostClaimed);
    }

    // ---------------------------------------------------------------- MentionParser

    private static PlayerSeat[] Seats(params string[] aliases) => [.. aliases.Select(Seat)];

    private static string[] Mentioned(string text, PlayerSeat[] seats, int max = 5) =>
        [.. MentionParser.Find(text, seats, max).Select(s => s.Alias)];

    [Theory]
    [InlineData("hey @Red Apple what do you think", new[] { "Red Apple" })]
    [InlineData("@red apple, really?", new[] { "Red Apple" })] // any letter case
    [InlineData("@Red Apple 2 is lying", new[] { "Red Apple 2" })] // the longer alias wins
    [InlineData("@Red Apple and @Red Apple 2", new[] { "Red Apple 2", "Red Apple" })]
    [InlineData("mail me at a@Red Apple", new string[0])] // inside a word
    [InlineData("@@Red Apple", new string[0])] // right after another @
    [InlineData("@Red Apples are great", new string[0])] // runs on into a word
    [InlineData("@Red Apple_x", new string[0])] // '_' is a word character
    [InlineData("Red Apple without the at sign", new string[0])]
    public void A_mention_is_an_at_sign_and_an_alias_standing_on_its_own(string text, string[] expected)
    {
        Assert.Equal(expected, Mentioned(text, Seats("Red Apple", "Red Apple 2", "Blue")));
    }

    [Fact]
    public void Only_so_many_mentions_count_and_each_player_once()
    {
        PlayerSeat[] seats = Seats("Ann", "Bob", "Cy");
        Assert.Equal(2, Mentioned("@Ann @Bob @Cy", seats, max: 2).Length);
        Assert.Equal(["Ann"], Mentioned("@Ann @Ann @ann", seats));
    }

    // ---------------------------------------------------------------- the batch content check

    private sealed class SlowFilter(Func<string, bool> allow) : IContentFilter
    {
        public async Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct)
        {
            // Later texts answer first, so the order of the answers cannot come from the order they finish in.
            await Task.Delay(Math.Max(0, 40 - text.Length), ct);
            return allow(text);
        }
    }

    [Fact]
    public async Task A_batch_check_answers_in_the_order_of_the_texts()
    {
        string[] texts = [.. Enumerable.Range(1, 20).Select(i => new string('x', i) + (i % 3 == 0 ? "bad" : ""))];
        bool[] allowed = await new SlowFilter(t => !t.Contains("bad")).CheckAllAsync(texts, AiKit.Family, default);
        Assert.Equal(texts.Select(t => !t.Contains("bad")), allowed);
    }

    [Fact]
    public async Task A_cancelled_batch_check_stops()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SlowFilter(_ => true).CheckAllAsync(["a", "b", "c"], AiKit.Family, cts.Token));
    }
}
