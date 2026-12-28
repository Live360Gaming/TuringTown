using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>
/// One short Turing Town game with a TV and two phones: every stage must bring its screen up on every page, the first
/// phone plays by touching its screen, and nothing may log an error. Small enough for CI: an exception in a screen's
/// <c>build()</c> passes every unit test and leaves a player with a black screen.
/// </summary>
public sealed class Smoke(Audit audit)
{
    public async Task<int> RunAsync()
    {
        await using IBrowser browser = await audit.LaunchAsync();
        Audit.Log($"browser {browser.BrowserType.Name} {browser.Version}");
        try { await PlayAsync(browser); }
        catch (Exception ex)
        {
            audit.Check(false, $"the game could be played: {ex.Message.Split('\n')[0]}");
            File.WriteAllText(Path.Combine(audit.Out, "exceptions.txt"), ex.ToString());
        }
        return audit.Finish();
    }

    private async Task PlayAsync(IBrowser browser)
    {
        var (tv, code, watch, api) = await Rooms.HostAsync(audit, browser);
        IPage p0 = await Rooms.PlayerAsync(audit, browser, "p0", code);
        IPage p1 = await Rooms.PlayerAsync(audit, browser, "p1", code);
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = true, saboteur = "Off" });
        await Rooms.StartAsync(watch, p0, p1);

        var seen = new List<string>();
        var missing = new List<string>();
        var idle = new List<string>();
        DateTime deadline = DateTime.UtcNow.AddMinutes(4);
        while (DateTime.UtcNow < deadline)
        {
            if (!watch.States.TryTake(out JsonElement state, TimeSpan.FromSeconds(1))) continue;
            string stage = state.GetProperty("stage").GetString()!;
            if (stage == "Lobby")
            {
                if (seen.Count > 0) break;
                continue;
            }
            string key = HostWatch.Key(state);
            seen.Add(key);
            Audit.Log($"stage {key}");
            (string Who, IPage Page, string Role)[] pages = [("tv", tv, "Host"), ("p0", p0, "Player"), ("p1", p1, "Player")];
            foreach ((string who, IPage page, string role) in pages)
            {
                string scene = Pascal(state.GetProperty("gameId").GetString()!) + role + stage;
                if (await Audit.WaitForSceneAsync(page, scene, 5000) && (await Screen.TextsAsync(page, scene)).Length > 0) continue;
                missing.Add($"{key} {who} (shows {string.Join(",", await Audit.ScenesAsync(page))})");
                await page.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, $"missing-{key}-{who}.png") });
            }

            if (stage == "Writing") await WriteAsync(p0, p1, state.GetProperty("round").GetInt32());
            else if (stage == "Lineup")
            {
                // The first phone's answer went in through its form.
                if (!state.GetRawText().Contains(Answer(0, state.GetProperty("round").GetInt32()))) idle.Add($"{key}: p0's typed answer is not on a card");
                if (!await Screen.TapCardAsync(p0)) idle.Add($"{key}: p0 has no card to tap");
                else if (!await Screen.LockInAsync(p0)) idle.Add($"{key}: p0 has no Lock in button");
                await PickAsync(p1, state);
            }
            else if (stage == "Reveal" && state.GetProperty("data").GetProperty("cards").EnumerateArray().Sum(c => c.GetProperty("picks").GetInt32()) is var picks and not 2)
                idle.Add($"{key}: {picks} picks counted, not 2");
        }

        string[] expected = ["Tutorial", .. Enumerable.Repeat(new[] { "Writing", "Lineup", "Reveal" }, 4).SelectMany(s => s), "Results"];
        string[] town = seen.Where(k => k.StartsWith("turing-town")).Select(k => k.Split('-')[2]).ToArray();
        audit.Check(town.SequenceEqual(expected), $"the game ran every stage in order ({string.Join(" ", town)})");
        audit.Check(seen.Contains("game-night-Finale-r0") && watch.Latest.GetProperty("stage").GetString() == "Lobby", "the night showed its Finale and went back to the lobby");
        audit.Check(missing.Count == 0, $"every stage's screen came up on the TV and both phones ({(missing.Count == 0 ? $"{seen.Count} stages" : string.Join("; ", missing))})");
        audit.Check(idle.Count == 0, $"answers typed and cards tapped on a phone reached the game ({(idle.Count == 0 ? "all" : string.Join("; ", idle))})");
        bool lobby = await Audit.WaitForSceneAsync(tv, "Host", 10000) && await Audit.WaitForSceneAsync(p0, "PlayerLobby", 10000) && await Audit.WaitForSceneAsync(p1, "PlayerLobby", 10000);
        audit.Check(lobby, "every page is back on its lobby screen");
        await watch.DisposeAsync();
    }

    private static string Answer(int player, int round) => $"smoke answer {player} in round {round}";

    private static async Task WriteAsync(IPage p0, IPage p1, int round)
    {
        await p0.Locator("textarea").First.FillAsync(Answer(0, round), new() { Timeout = 5000 });
        await p0.Locator("button.tt-submit").First.ClickAsync(new() { Timeout = 5000 });
        await Audit.ActAsync(p1, "answer", new { text = Answer(1, round) });
    }

    /// <summary>The second phone locks in the way its screen would, for the first card that is not its own.</summary>
    private static async Task PickAsync(IPage page, JsonElement state)
    {
        foreach (JsonElement card in state.GetProperty("data").GetProperty("cards").EnumerateArray())
        {
            try { await Audit.ActAsync(page, "lock", new { cardIds = new[] { card.GetProperty("id").GetString() } }); return; }
            catch (PlaywrightException) { /* its own card */ }
        }
    }

    // As core/director.js names a stage's scene.
    private static string Pascal(string id) => string.Concat(id.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
