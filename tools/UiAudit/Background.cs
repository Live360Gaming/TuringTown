using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>
/// The TV in a real, headed browser with the browser's own background policies on (Playwright normally turns them
/// off): it loses focus to another window, sits in a background tab, is minimised, and is hidden for over five minutes
/// with sound and in silence. Each time the server's own stream shows whether the game moved on, whether the TV still
/// acknowledged its transitions before the server's cap, and the page shows whether narration started (and never
/// twice at once). The phones run in a separate headless browser.
/// </summary>
public sealed class Background(Audit audit)
{
    // Records every sound buffer the TV starts (Phaser plays music and narration through Web Audio).
    private const string AudioProbe = """
        (() => {
            const log = [];
            window.__ttAudio = log;
            const start = AudioBufferSourceNode.prototype.start;
            AudioBufferSourceNode.prototype.start = function (...args) {
                log.push({at: performance.now(), duration: this.buffer ? this.buffer.duration : 0, hidden: document.hidden});
                return start.apply(this, args);
            };
        })();
        """;

    private IBrowser _tvBrowser = null!;
    private IBrowser _phones = null!;

    private sealed record Condition(string Name, int HoldSeconds, bool Silent, Func<IPage, Task<Func<Task>>> Apply);

    public async Task<int> RunAsync()
    {
        await using IBrowser tvBrowser = await audit.LaunchAsync(headed: true, realBackground: true);
        await using IBrowser phones = await audit.LaunchAsync();
        _tvBrowser = tvBrowser;
        _phones = phones;
        Audit.Log($"browser {tvBrowser.BrowserType.Name} {tvBrowser.Version} (headed, background throttling on)");

        Condition[] conditions =
        [
            new("another window has focus", 60, false, async tv =>
            {
                IPage other = await (await _tvBrowser.NewContextAsync()).NewPageAsync();
                await other.GotoAsync("about:blank");
                await other.BringToFrontAsync();
                return async () => await other.Context.CloseAsync();
            }),
            new("minimised", 90, false, async tv =>
            {
                await SetWindowStateAsync(tv, "minimized");
                return async () => await SetWindowStateAsync(tv, "normal");
            }),
            new("another tab, hidden for 6 minutes, with music", 360, false, async tv =>
            {
                IPage tab = await tv.Context.NewPageAsync();
                await tab.GotoAsync("about:blank");
                await tab.BringToFrontAsync();
                return async () => { await tab.CloseAsync(); await tv.BringToFrontAsync(); };
            }),
            new("another tab, hidden for 6 minutes, silent", 360, true, async tv =>
            {
                IPage tab = await tv.Context.NewPageAsync();
                await tab.GotoAsync("about:blank");
                await tab.BringToFrontAsync();
                return async () => { await tab.CloseAsync(); await tv.BringToFrontAsync(); };
            }),
        ];

        foreach (Condition condition in conditions)
        {
            try { await RunOneAsync(condition); }
            catch (Exception ex) { audit.Check(false, $"{condition.Name}: {ex.Message.Split('\n')[0]}"); }
        }
        return audit.Finish();
    }

    private static async Task SetWindowStateAsync(IPage page, string state)
    {
        ICDPSession cdp = await page.Context.NewCDPSessionAsync(page);
        JsonElement? window = await cdp.SendAsync("Browser.getWindowForTarget");
        int id = window!.Value.GetProperty("windowId").GetInt32();
        await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object> { ["windowId"] = id, ["bounds"] = new Dictionary<string, object> { ["windowState"] = state } });
    }

    private async Task RunOneAsync(Condition condition)
    {
        Audit.Log($"-- {condition.Name}");
        IBrowserContext tvContext = await _tvBrowser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 720 } });
        await tvContext.AddInitScriptAsync(AudioProbe);
        // The host's volume lives in localStorage; 0 makes the whole run silent (the browser may then throttle harder).
        await tvContext.AddInitScriptAsync($"localStorage.setItem('turingtown.volume', '{(condition.Silent ? 0 : 0.8)}');");
        IPage tv = await audit.WatchAsync(await tvContext.NewPageAsync(), "tv");
        await audit.OpenAsync(tv);
        if (!await Audit.WaitForSceneAsync(tv, "MainMenu", 30000)) throw new Exception("the TV did not reach the menu");
        // A click first: browsers only let a page play sound after the person has interacted with it.
        Task<IResponse> created = tv.WaitForResponseAsync(r => r.Url.Contains("/api/room/create"));
        await Night.Tap(tv, "MainMenu", "hostBtn", touch: false);
        JsonElement room = await (await created).JsonAsync() ?? throw new Exception("no room");
        string code = room.GetProperty("roomCode").GetString()!;
        await using HostWatch watch = await HostWatch.ConnectAsync(audit.Url, code, room.GetProperty("hostToken").GetString()!);
        var api = new RoomApi(audit.Url, code, room.GetProperty("hostToken").GetString()!);

        var players = new List<IPage>();
        for (int i = 0; i < 2; i++)
        {
            IPage p = await audit.NewPageAsync(_phones, $"p{i}", 390, 844, touch: true);
            await audit.OpenAsync(p);
            await Audit.WaitForSceneAsync(p, "MainMenu", 30000);
            await Night.Tap(p, "MainMenu", "playerBtn", touch: true);
            await Audit.WaitForSceneAsync(p, "Player");
            await p.Locator("input").First.FillAsync(code);
            await p.Keyboard.PressAsync("Enter");
            await Audit.WaitAsync(async () => (await Audit.SessionAsync(p))?.Joined == true, 15000);
            players.Add(p);
        }
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = true });
        foreach (IPage p in players) await Audit.InvokeAsync(p, "SetReady", true);
        await Task.Delay(800);
        await Night.Tap(tv, "Host", "startBtn", touch: false);
        await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() != "Lobby"), 15000);

        // Into the background.
        var startedAt = DateTime.UtcNow;
        long seqBefore = watch.StageSeq;
        Func<Task> restore = await condition.Apply(tv);
        await Task.Delay(1500);
        string visibility = await tv.EvaluateAsync<string>("() => `${document.visibilityState}, focus ${document.hasFocus()}`");
        Audit.Log($"  TV page: {visibility}");
        await Task.Delay(TimeSpan.FromSeconds(condition.HoldSeconds));
        var backAt = DateTime.UtcNow;
        await restore();
        await Task.Delay(3000);

        // What happened while the TV was not in front.
        var history = watch.History.Where(h => h.At >= startedAt && h.At <= backAt).ToList();
        long stagesWhileAway = watch.StageSeq - seqBefore;
        var intros = Durations(watch.History.ToList(), startedAt, backAt).Where(d => d.Stage == "Tutorial").ToList();
        var capped = intros.Where(t => t.Seconds >= IntroCapSeconds).ToList();
        var audio = (await tv.EvaluateAsync<JsonElement>("() => window.__ttAudio ?? []")).EnumerateArray()
            .Select(a => (At: a.GetProperty("at").GetDouble(), Duration: a.GetProperty("duration").GetDouble(), Hidden: a.GetProperty("hidden").GetBoolean())).ToList();
        int startedHidden = audio.Count(a => a.Hidden);
        // The same line twice at once: two buffers of the same length (a narration line, over 1 s) overlapping in time.
        int doubles = audio.Where(a => a.Duration > 1).GroupBy(a => Math.Round(a.Duration, 2))
            .Sum(g => g.OrderBy(a => a.At).Zip(g.OrderBy(a => a.At).Skip(1)).Count(pair => pair.Second.At - pair.First.At < pair.First.Duration * 1000 - 50));
        string tvStage = (await Audit.SessionAsync(tv))?.Stage ?? "";
        string serverStage = watch.Latest.GetProperty("stage").GetString()!;

        audit.Check(stagesWhileAway > 0, $"{condition.Name}: the game moved on while the TV was away ({stagesWhileAway} stages; TV page was {visibility})");
        audit.Check(await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv))?.StageSeq == watch.StageSeq, 10000),
            $"{condition.Name}: back in front, the TV shows the current stage (TV {tvStage}, server {serverStage})");
        bool throttledHard = condition.Silent && condition.HoldSeconds > 300;
        string ack = $"{condition.Name}: intros ended by the TV before the server's cap: {intros.Count - capped.Count}/{intros.Count}"
            + (capped.Count > 0 ? $" (ran to the cap: {string.Join(", ", capped.Select(c => $"{c.Key} {c.Seconds:0.0}s"))})" : "");
        if (throttledHard)
            Audit.Log($"  MEASURED {ack} (silent and hidden over 5 minutes: the browser may run timers once a minute; the server's cap keeps the game moving)");
        else
            audit.Check(intros.Count > 0 && capped.Count == 0, ack);
        if (!condition.Silent)
            audit.Check(startedHidden > 0 || !visibility.StartsWith("hidden"), $"{condition.Name}: sound kept starting while away ({audio.Count} buffers, {startedHidden} started hidden)");
        audit.Check(doubles == 0, $"{condition.Name}: no sound played twice at once ({doubles} overlaps)");
        audit.WriteReport($"timings-{string.Concat(condition.Name.Where(char.IsLetterOrDigit))}.txt",
            Durations(watch.History.ToList(), startedAt, DateTime.UtcNow).Select(d => $"{d.Key,-45} {d.Seconds,6:0.0}s"));

        await tvContext.CloseAsync();
        foreach (IPage p in players) await p.Context.CloseAsync();
    }

    /// <summary>An intro at least this long ran to the server's cap (the audit settings' TutorialMaxSeconds, 15 or 20).</summary>
    internal const double IntroCapSeconds = 14.5;

    internal static List<(string Key, string Stage, double Seconds)> Durations(List<(DateTime At, JsonElement State)> history, DateTime from, DateTime to)
    {
        var result = new List<(string, string, double)>();
        for (int i = 0; i < history.Count; i++)
        {
            var (at, state) = history[i];
            if (at < from || at > to) continue;
            long seq = state.GetProperty("stageSeq").GetInt64();
            if (i > 0 && history[i - 1].State.GetProperty("stageSeq").GetInt64() == seq) continue;
            int next = history.FindIndex(i + 1, h => h.State.GetProperty("stageSeq").GetInt64() != seq);
            if (next < 0) continue;
            result.Add((HostWatch.Key(state), state.GetProperty("stage").GetString()!, (history[next].At - at).TotalSeconds));
        }
        return result;
    }
}
