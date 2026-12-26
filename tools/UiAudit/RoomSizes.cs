using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>
/// Turing Town in the rooms the full night never shows: the biggest (four players and a bot, five cards) and the smallest
/// (two players and two bots, of which one writes each round: three cards). Both play at once. The stages and viewports are in
/// coverage.json's <c>roomSizes</c>; as in <c>capture</c>, the room is paused for its shots and a missing one fails.
/// </summary>
public sealed class RoomSizes(Audit audit)
{
    private sealed record Moment(string Stage, int Round);

    private readonly ConcurrentBag<string> _missing = [];
    private readonly ConcurrentBag<string> _problems = [];
    private int _shots;

    public async Task<int> RunAsync()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "coverage.json")));
        JsonElement plan = doc.RootElement.GetProperty("roomSizes");
        var tvSizes = Sizes(plan, "tvViewports", Audit.TvSizes);
        var phoneSizes = Sizes(plan, "phoneViewports", Audit.PhoneSizes);
        Moment[] moments = plan.GetProperty("rows").EnumerateArray()
            .Select(r => new Moment(r.GetProperty("stage").GetString()!, r.GetProperty("round").GetInt32())).ToArray();

        await using IBrowser browser = await audit.LaunchAsync();
        audit.ReduceMotion = true;
        string gagKey = Audit.LongestGagKey(Options.FindRepoRoot());
        await Task.WhenAll(plan.GetProperty("rooms").EnumerateArray().Select(async room =>
        {
            int humans = room.GetProperty("humans").GetInt32(), bots = room.GetProperty("bots").GetInt32();
            try { await PlayAsync(browser, room, humans, bots, moments, tvSizes, phoneSizes, gagKey); }
            catch (Exception ex) { audit.Check(false, $"{humans} players and {bots} bots: {ex.Message.Split('\n')[0]}"); }
        }));

        audit.WriteReport("missing.txt", _missing.Order());
        audit.WriteReport("reachability.txt", _problems.Order());
        audit.Check(_missing.IsEmpty && _shots > 0, $"every expected capture was taken ({_shots} captures, {_missing.Count} missing; see missing.txt)");
        audit.Check(_problems.IsEmpty, $"every control is reachable at every viewport, and no gag's caption covers a TV button ({_problems.Count} captures with problems; see reachability.txt)");
        return audit.Finish();
    }

    private static (string Name, int W, int H)[] Sizes(JsonElement plan, string key, (string Name, int W, int H)[] all) =>
        plan.GetProperty(key).EnumerateArray().Select(v => all.Single(s => s.Name == v.GetString())).ToArray();

    private async Task PlayAsync(IBrowser browser, JsonElement room, int humans, int bots, Moment[] moments,
        (string Name, int W, int H)[] tvSizes, (string Name, int W, int H)[] phoneSizes, string gagKey)
    {
        string label = $"{humans}p{bots}b";
        var (tv, code, watch, api) = await Rooms.HostAsync(audit, browser, $"{label}-tv", 1920, 1080);
        var players = new List<IPage>();
        for (int i = 0; i < humans; i++) players.Add(await Rooms.PlayerAsync(audit, browser, $"{label}-p{i}", code));
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = false, saboteur = "Off" });
        await Rooms.StartAsync(watch, [.. players]);

        var left = moments.ToList();
        DateTime deadline = DateTime.UtcNow.AddMinutes(10);
        while (left.Count > 0 && DateTime.UtcNow < deadline)
        {
            if (!watch.States.TryTake(out JsonElement state, TimeSpan.FromSeconds(1))) continue;
            string stage = state.GetProperty("stage").GetString()!;
            int round = state.GetProperty("round").GetInt32();
            if (stage == "Lobby") continue;
            foreach (IPage page in players.Append(tv))
                await Audit.WaitAsync(async () => (await Audit.SessionAsync(page))?.StageSeq == state.GetProperty("stageSeq").GetInt64(), 5000);

            if (stage == "Lineup" && round == 1)
            {
                JsonElement data = state.GetProperty("data");
                int cards = data.GetProperty("cards").GetArrayLength(), ai = data.GetProperty("aiCards").GetInt32();
                int seats = watch.RosterCount;
                audit.Check(cards == room.GetProperty("cards").GetInt32() && ai == room.GetProperty("aiCards").GetInt32() && seats == humans + bots,
                    $"{label}: {seats} seats, {cards} cards, {ai} of them an AI's");
            }
            if (left.Find(m => m.Stage == stage && m.Round == round) is { } moment)
            {
                left.Remove(moment);
                await ShootAsync(watch, state, label, tv, players[0], tvSizes, phoneSizes, gagKey);
            }
            if (stage == "Writing")
                for (int i = 0; i < humans; i++) await ActAsync(players[i], "answer", new { text = Answer(i, round) });
            else if (stage == "Lineup")
                foreach (IPage page in players) await PickAsync(page, state);
        }
        foreach (Moment m in left) _missing.Add($"{label} {m.Stage} r{m.Round}: never reached");

        await watch.InvokeAsync("CloseRoom");
        await watch.DisposeAsync();
        foreach (IPage page in players.Append(tv)) await page.Context.CloseAsync();
    }

    private async Task ShootAsync(HostWatch watch, JsonElement state, string label, IPage tv, IPage phone,
        (string Name, int W, int H)[] tvSizes, (string Name, int W, int H)[] phoneSizes, string gagKey)
    {
        long stageSeq = state.GetProperty("stageSeq").GetInt64();
        string key = $"{label}-{state.GetProperty("stage").GetString()}-r{state.GetProperty("round").GetInt32()}";
        // The cards have arrived, and the Reveal has turned them over.
        await Task.Delay(state.GetProperty("stage").GetString() == "Reveal" ? 4000 : 1500);
        await watch.InvokeAsync("SetPaused", true);
        try
        {
            string dir = Path.Combine(audit.Out, key);
            Directory.CreateDirectory(dir);
            await Task.WhenAll(SeriesAsync(tv, "tv", tvSizes, (1920, 1080)), SeriesAsync(phone, "p0", phoneSizes, (390, 844)));
            if (watch.StageSeq != stageSeq) _missing.Add($"{key}: the stage changed during the capture");
            else Audit.Log($"shot {key}");

            async Task SeriesAsync(IPage page, string client, (string Name, int W, int H)[] sizes, (int W, int H) home)
            {
                foreach (var (name, w, h) in sizes)
                {
                    await page.SetViewportSizeAsync(w, h);
                    await Task.Delay(450);
                    await page.ScreenshotAsync(new() { Path = Path.Combine(dir, $"{client}__{name}.png") });
                    Interlocked.Increment(ref _shots);
                    string problems = client == "tv" ? await Audit.GagRoomAsync(page, gagKey) : await Audit.ReachabilityAsync(page);
                    if (problems.Length > 0) _problems.Add($"{key} {client} {name}: {problems}");
                }
                await page.SetViewportSizeAsync(home.W, home.H);
                await Task.Delay(450);
            }
        }
        finally { await watch.InvokeAsync("SetPaused", false); }
        // The pages hear about the resume before anyone acts.
        await Audit.WaitAsync(() => Task.FromResult(!watch.Paused), 3000);
    }

    // The longest a card can be, a short one, one unbroken word, and an ordinary one.
    private static string Answer(int player, int round) => ((player + round) % 4) switch
    {
        0 => "my landlord, but only on the day the rent is due and he wants to chat about lol",
        1 => "soup",
        2 => "Pneumonoultramicroscopicsilicovolcanoconiosisxyz",
        _ => "a raccoon in a trench coat"
    };

    private static async Task<bool> ActAsync(IPage page, string action, object payload)
    {
        try { await Audit.ActAsync(page, action, payload); return true; }
        catch (PlaywrightException ex) { Audit.Log($"  {action}: {ex.Message.Split('\n')[0]}"); return false; }
    }

    private static async Task PickAsync(IPage page, JsonElement state)
    {
        foreach (JsonElement card in state.GetProperty("data").GetProperty("cards").EnumerateArray())
        {
            try { await Audit.ActAsync(page, "pick", new { cardId = card.GetProperty("id").GetString() }); return; }
            catch (PlaywrightException) { /* its own card */ }
        }
    }
}
