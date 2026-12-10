using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// Turing Town's win bonus is its own setting (TuringTown:WinPoints). It used to be a night setting, and a deployment that
/// still sets GameNight:TuringTownWinPoints keeps its value.
/// </summary>
public class TuringTownWinPointsTests
{
    [Theory]
    [InlineData(null, null, TuringTownOptions.DefaultWinPoints)]
    [InlineData(null, "500", 500)]
    [InlineData("700", "500", 700)]
    public async Task The_winning_side_gets_the_configured_bonus(string? winPoints, string? oldKey, int expected)
    {
        Dictionary<string, string> settings = [];
        if (winPoints is not null) settings["TuringTown:WinPoints"] = winPoints;
        if (oldKey is not null) settings["GameNight:TuringTownWinPoints"] = oldKey;

        await using GameModuleContractTests.ContractRun run = new(TuringTownModule.Id, settings: settings);
        await run.UntilAsync(() => run.Outcome.IsCompleted, "the end of the game", () =>
        {
            if (run.Engine is IAwaitsContinue { AwaitingContinue: not null } awaiting) awaiting.Continue();
            return Task.CompletedTask;
        });

        GameResult result = await run.Outcome;
        Assert.True(result.Completed);
        Award win = Assert.Single(result.Awards, a => a.Reason == "won Turing Town");
        Assert.Equal(expected, win.Points);
        Assert.IsType<AwardRecipient.Team>(win.Recipient);
    }
}
