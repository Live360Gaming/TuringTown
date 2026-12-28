using Microsoft.Extensions.Time.Testing;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

public class GameClockTests
{
    // The timer runs out while the wait has not noticed the pause yet, as on a server too busy to tell it.
    [Fact]
    public async Task A_wait_does_not_end_because_its_time_ran_out_during_a_pause()
    {
        for (int i = 0; i < 200; i++)
        {
            FakeTimeProvider time = new();
            GameClock clock = new(time, CancellationToken.None);
            Task wait = clock.WaitAsync(TimeSpan.FromSeconds(10));

            time.Advance(TimeSpan.FromSeconds(4));
            Assert.True(clock.Pause());
            time.Advance(TimeSpan.FromSeconds(30));
            Assert.True(clock.Resume());
            await Task.Delay(1);
            Assert.False(wait.IsCompleted, $"try {i}: the wait ended with 6 s to go");

            for (int step = 0; step < 100 && !wait.IsCompleted; step++)
            {
                time.Advance(TimeSpan.FromSeconds(6));
                await Task.Delay(1);
            }
            await wait.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
