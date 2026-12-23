using System.Runtime.CompilerServices;
using TuringTown.Models;
using TuringTown.Services.Games;
using TuringTown.Tests.Baselines;

namespace TuringTown.Tests;

/// <summary>
/// Plays several whole nights in one room, every game, and checks that once a night is over nothing still holds it or
/// any of its engines: a night that stayed reachable would grow the server's memory with every night it hosts.
/// </summary>
public class LeakProbeTests
{
    [Fact]
    public async Task A_finished_night_and_its_engines_can_be_collected()
    {
        await using NightRun run = new(["turing-town", "witty-bits", "shout-out"]);
        List<WeakReference> nights = [];
        List<WeakReference> engines = [];

        for (int i = 0; i < 3; i++)
        {
            (WeakReference night, List<WeakReference> played) = await PlayOneAsync(run);
            nights.Add(night);
            engines.AddRange(played);
        }

        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(50);
        }

        Assert.True(engines.Count >= 9, $"expected the engines of 3 games x 3 nights, saw {engines.Count}");
        Assert.Empty(nights.Where(w => w.IsAlive).Select(w => w.Target!.GetType().Name));
        Assert.Empty(engines.Where(w => w.IsAlive).Select(w => w.Target!.GetType().Name));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference, List<WeakReference>)> PlayOneAsync(NightRun run)
    {
        List<WeakReference> engines = [];
        using CancellationTokenSource stop = new();
        Task watch = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (run.Coordinator.TryGetEngine(run.Room, out IGameEngine? engine) && !engines.Any(w => ReferenceEquals(w.Target, engine)))
                    lock (engines) engines.Add(new WeakReference(engine));
                await Task.Delay(1);
            }
        });

        WeakReference night = await StartAndPlayAsync(run);
        stop.Cancel();
        await watch;
        return (night, engines);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> StartAndPlayAsync(NightRun run)
    {
        foreach (Player player in run.Players) Assert.Equal(ReadyError.None, run.Room.TrySetReady(player.Id, true));
        Task play = run.PlayAsync();
        GameNight? night = null;
        while (night is null && !play.IsCompleted) run.Coordinator.TryGetNight(run.Room, out night);
        WeakReference weak = new(night);
        night = null;
        await play;
        return weak;
    }
}
