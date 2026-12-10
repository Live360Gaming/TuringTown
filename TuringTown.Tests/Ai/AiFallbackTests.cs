using Microsoft.Extensions.Logging.Abstractions;
using TuringTown.Services.Ai;

namespace TuringTown.Tests;

public class AiFallbackTests
{
    [Fact]
    public async Task A_call_that_ignores_its_token_still_times_out()
    {
        TaskCompletionSource<string> never = new();
        AiAttempt<string> attempt = await AiFallback.TryAsync("test", TimeSpan.FromMilliseconds(50), _ => never.Task, NullLogger.Instance, default)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(attempt.Ok);
    }

    [Fact]
    public async Task A_failing_call_is_answered_by_the_backup_and_a_good_one_is_not()
    {
        string failed = await AiFallback.RunAsync<string>("test", TimeSpan.FromSeconds(5), _ => throw new InvalidOperationException("boom"),
            _ => Task.FromResult("backup"), NullLogger.Instance, default);
        string worked = await AiFallback.RunAsync("test", TimeSpan.FromSeconds(5), _ => Task.FromResult("model"),
            _ => Task.FromResult("backup"), NullLogger.Instance, default);

        Assert.Equal("backup", failed);
        Assert.Equal("model", worked);
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_swallowed()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AiFallback.TryAsync("test", TimeSpan.FromSeconds(5), c => Task.Delay(1000, c).ContinueWith(_ => "x", c), NullLogger.Instance, cts.Token));
    }
}
