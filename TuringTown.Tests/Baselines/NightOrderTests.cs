using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// Every order of the registered games, and every game on its own, plays as a whole night with the real engines. No game
/// may depend on another having been played first (a game that reads what an earlier one learned must work without it).
/// </summary>
public class NightOrderTests
{
    private static string[] RegisteredGames()
    {
        using WebApplicationFactory<Program> factory = new();
        return factory.Services.GetRequiredService<GameCatalog>().Modules.Select(m => m.GameId).ToArray();
    }

    public static TheoryData<string> EveryOrder()
    {
        TheoryData<string> orders = [];
        foreach (IReadOnlyList<string> order in Permutations(RegisteredGames())) orders.Add(string.Join(",", order));
        return orders;
    }

    public static TheoryData<string, bool> EverySingleGame()
    {
        TheoryData<string, bool> games = [];
        foreach (string id in RegisteredGames())
        {
            games.Add(id, true);
            games.Add(id, false);
        }
        return games;
    }

    private static IEnumerable<IReadOnlyList<string>> Permutations(IReadOnlyList<string> items) =>
        items.Count <= 1
            ? [items]
            : items.SelectMany((first, i) => Permutations(items.Where((_, j) => j != i).ToArray()).Select(rest => (IReadOnlyList<string>)[first, .. rest]));

    /// <summary>The games in the order their states were sent (a run of states of one game counts once).</summary>
    private static string[] GamesPlayed(GameState[] states) =>
        states.Select(s => s.GameId).Where(id => id != GameIds.Night)
            .Aggregate(new List<string>(), (played, id) =>
            {
                if (played.Count == 0 || played[^1] != id) played.Add(id);
                return played;
            }).ToArray();

    [Theory]
    [MemberData(nameof(EveryOrder))]
    public async Task Any_order_the_host_picks_plays_through_to_the_lobby(string order)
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

    [Theory]
    [MemberData(nameof(EverySingleGame))]
    public async Task One_game_on_its_own_plays_and_ends_with_the_finale_only_when_asked(string gameId, bool finalReveal)
    {
        await using NightRun run = new([gameId], finalReveal);
        await run.PlayAsync();
        GameState[] states = run.States;

        Assert.Equal([gameId], GamesPlayed(states));
        Assert.DoesNotContain(states, s => s.Stage is NightStages.Planning or NightStages.Scoreboard);
        Assert.Equal(finalReveal, states.Any(s => s.Stage == NightStages.Finale));
    }

    [Fact]
    public async Task The_AI_s_order_plays_every_game_once()
    {
        await using NightRun run = new([]);
        await run.PlayAsync();

        Assert.Contains(run.States, s => s.Stage == NightStages.Planning);
        Assert.Equal(RegisteredGames().Order(), GamesPlayed(run.States).Order());
    }
}
