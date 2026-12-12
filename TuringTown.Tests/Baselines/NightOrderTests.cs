using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// Orders of the registered games, and every game on its own, play as a whole night with the real engines. No game may
/// depend on another having been played first (a game that reads what an earlier one learned must work without it). The
/// orders put each game in each position, forwards and backwards, so their number grows with the games, not their
/// factorial. Each night takes seconds, and xUnit runs the tests of one class one after another, so they are split over
/// several classes (below) that run side by side.
/// </summary>
internal static class NightOrders
{
    public static string[] RegisteredGames()
    {
        using WebApplicationFactory<Program> factory = new();
        return factory.Services.GetRequiredService<GameCatalog>().Modules.Select(m => m.GameId).ToArray();
    }

    /// <summary>Each rotation of <paramref name="items"/>: every item comes once in every position.</summary>
    public static IEnumerable<string[]> Rotations(string[] items) =>
        Enumerable.Range(0, items.Length).Select(shift => items.Skip(shift).Concat(items.Take(shift)).ToArray());

    public static TheoryData<string> Orders(IEnumerable<string[]> orders, IEnumerable<string[]>? except = null)
    {
        HashSet<string> skip = [.. (except ?? []).Select(o => string.Join(",", o))];
        TheoryData<string> data = [];
        foreach (string order in orders.Select(o => string.Join(",", o)).Distinct().Where(o => !skip.Contains(o)))
            data.Add(order);
        return data;
    }

    /// <summary>The games in the order their states were sent (a run of states of one game counts once).</summary>
    public static string[] GamesPlayed(GameState[] states) =>
        states.Select(s => s.GameId).Where(id => id != GameIds.Night)
            .Aggregate(new List<string>(), (played, id) =>
            {
                if (played.Count == 0 || played[^1] != id) played.Add(id);
                return played;
            }).ToArray();

    public static async Task PlaysThroughAsync(string order)
    {
        string[] games = order.Split(',');
        await using NightRun run = new(games);
        await run.PlayAsync();
        GameState[] states = run.States;

        Assert.Equal(games, GamesPlayed(states));
        Assert.DoesNotContain(states, s => s.Stage == NightStages.Planning);
        Assert.Equal(games.Length - 1, states.Where(s => s.Stage == NightStages.Scoreboard).Select(s => s.StageSeq).Distinct().Count());
        Assert.Contains(states, s => s.Stage == NightStages.Finale);
        // Not every game ends on a Results screen (a game without IAwaitsContinue just ends), so that is not checked here.
    }
}

/// <summary>Every game in every position, in the registered order's rotations.</summary>
public class NightOrderTests
{
    public static TheoryData<string> Forwards() => NightOrders.Orders(NightOrders.Rotations(NightOrders.RegisteredGames()));

    [Theory]
    [MemberData(nameof(Forwards))]
    public Task Any_order_the_host_picks_plays_through_to_the_lobby(string order) => NightOrders.PlaysThroughAsync(order);
}

/// <summary>The same, in the reversed order's rotations (those not already played forwards).</summary>
public class NightOrderReversedTests
{
    public static TheoryData<string> Backwards()
    {
        string[] games = NightOrders.RegisteredGames();
        return NightOrders.Orders(NightOrders.Rotations(Enumerable.Reverse(games).ToArray()), except: NightOrders.Rotations(games));
    }

    [Theory]
    [MemberData(nameof(Backwards))]
    public Task Any_order_the_host_picks_plays_through_to_the_lobby(string order) => NightOrders.PlaysThroughAsync(order);
}

public class SingleGameNightTests
{
    public static TheoryData<string, bool> EverySingleGame()
    {
        TheoryData<string, bool> games = [];
        foreach (string id in NightOrders.RegisteredGames())
        {
            games.Add(id, true);
            games.Add(id, false);
        }
        return games;
    }

    [Theory]
    [MemberData(nameof(EverySingleGame))]
    public async Task One_game_on_its_own_plays_and_ends_with_the_finale_only_when_asked(string gameId, bool finalReveal)
    {
        await using NightRun run = new([gameId], finalReveal);
        await run.PlayAsync();
        GameState[] states = run.States;

        Assert.Equal([gameId], NightOrders.GamesPlayed(states));
        Assert.DoesNotContain(states, s => s.Stage is NightStages.Planning or NightStages.Scoreboard);
        Assert.Equal(finalReveal, states.Any(s => s.Stage == NightStages.Finale));
    }
}

public class AiNightOrderTests
{
    [Fact]
    public async Task The_AI_s_order_plays_every_game_once()
    {
        await using NightRun run = new([]);
        await run.PlayAsync();

        Assert.Contains(run.States, s => s.Stage == NightStages.Planning);
        Assert.Equal(NightOrders.RegisteredGames().Order(), NightOrders.GamesPlayed(run.States).Order());
    }
}
