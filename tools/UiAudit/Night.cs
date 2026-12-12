using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>One capture of one client at one viewport, as written to manifest.json.</summary>
public sealed record Capture(string Game, string Stage, string? Beat, int Round, long StageSeq, int Occurrence, string Client, string Viewport, string File, string Problems);

/// <summary>
/// A whole game night: a TV and three phones join through the UI, players 0 and 1 play (through their own pages'
/// sessions), player 2 stays idle so stages run their full time.
///  - capture: at every new stage the server is paused, the stage is confirmed before and after the shots, every
///    viewport is shot and checked for reachability, and the pause is always released. Coverage is then checked
///    against coverage.json.
///  - plain: nothing is paused; stage timings, console errors and one TV shot per stage are recorded.
/// </summary>
public sealed class Night(Audit audit, bool capture)
{
    private static readonly string[] Texts =
    [
        "pizza, obviously",
        "honestly i think pineapple on pizza is fine but only if theres also jalapenos otherwise its just sweet bread lol",
        "Supercalifragilisticexpialidociousnessessness is my answer and I am sticking with it no matter what anyone says"
    ];

    // Witty Bits answers are capped at 80 characters: a short one, a long one, one unbroken 49-letter word.
    private static readonly string[] WittyTexts =
    [
        "a raccoon in a trench coat",
        "my landlord, but only on the day the rent is due and he wants to chat lol",
        "Pneumonoultramicroscopicsilicovolcanoconiosisxyz"
    ];

    // The gag whose caption is the tallest, for the TV check that a gag's caption covers no button.
    private readonly string _gagKey = Audit.LongestGagKey(Options.FindRepoRoot());
    private readonly ConcurrentBag<Capture> _captures = [];
    private readonly ConcurrentBag<string> _misses = [];
    // Animations (core/ui/motion.js) that broke the rules: any at all under reduced motion, or one still running past
    // the reveal budget with motion on.
    private readonly ConcurrentBag<string> _motion = [];
    private const int MotionBudgetMs = 2000;
    private readonly ConcurrentDictionary<long, bool> _captured = new();
    private readonly SemaphoreSlim _shootLock = new(1, 1);
    private readonly List<(string Key, long StageSeq, bool BuzzSent)> _buzzes = [];
    private int _dirSeq;
    private HostWatch _watch = null!;
    private IPage _tv = null!;
    private readonly List<IPage> _players = [];

    private sealed record Target(IPage Page, string Client, (string Name, int W, int H)[] Sizes, (int W, int H) Home);

    private Target Tv => new(_tv, "tv", Audit.TvSizes, (1920, 1080));
    private Target Leader => new(_players[0], "p0-leader", Audit.PhoneSizes, (390, 844));
    private Target One(int i) => new(_players[i], $"p{i}", [("iphone14-390x844", 390, 844)], (390, 844));

    public async Task<int> RunAsync()
    {
        await using IBrowser browser = await audit.LaunchAsync();
        Audit.Log($"browser {browser.BrowserType.Name} {browser.Version}");
        audit.ReduceMotion = capture;

        // ---------------------------------------------------------------- the TV: menu, then a room
        _tv = await audit.NewPageAsync(browser, "tv", 1920, 1080, touch: false);
        await audit.OpenAsync(_tv);
        Require(await Audit.WaitForSceneAsync(_tv, "MainMenu", 30000), "the TV reaches the menu");
        await Task.Delay(1500);
        if (capture) await ShootStaticAsync("menu", [Tv]);

        Task<IResponse> created = _tv.WaitForResponseAsync(r => r.Url.Contains("/api/room/create"));
        await Tap(_tv, "MainMenu", "hostBtn", touch: false);
        JsonElement room = await (await created).JsonAsync() ?? throw new Exception("no room");
        string code = room.GetProperty("roomCode").GetString()!;
        // Held in memory only: never logged or written.
        string hostToken = room.GetProperty("hostToken").GetString()!;
        Audit.Log($"room {code}");
        Require(await Audit.WaitAsync(async () => (await Audit.SessionAsync(_tv))?.Joined == true, 15000), "the TV joins its room");
        await Task.Delay(1500);
        if (capture) await ShootStaticAsync("host-lobby-empty", [Tv]);

        // ---------------------------------------------------------------- phones join through the UI
        for (int i = 0; i < 3; i++)
        {
            IPage p = await audit.NewPageAsync(browser, $"p{i}", 390, 844, touch: true);
            _players.Add(p);
            await audit.OpenAsync(p);
            Require(await Audit.WaitForSceneAsync(p, "MainMenu", 30000), $"p{i} reaches the menu");
            await Task.Delay(1200);
            if (capture && i == 0) await ShootStaticAsync("menu", [Leader]);
            await Tap(p, "MainMenu", "playerBtn", touch: true);
            Require(await Audit.WaitForSceneAsync(p, "Player"), $"p{i} opens the join form");
            await Task.Delay(800);
            if (capture && i == 0) await ShootStaticAsync("join-form", [Leader]);
            await p.Locator("input").First.FillAsync(code);
            await p.Keyboard.PressAsync("Enter");
            Require(await Audit.WaitAsync(async () => (await Audit.SessionAsync(p))?.Joined == true, 15000), $"p{i} joins");
            await Task.Delay(800);
        }

        _watch = await HostWatch.ConnectAsync(audit.Url, code, hostToken);
        var api = new RoomApi(audit.Url, code, hostToken);
        if (capture) await ShootStaticAsync("lobby-not-ready", [Tv, Leader, One(1)]);
        foreach (int i in new[] { 0, 1 }) await Try(() => Audit.InvokeAsync(_players[i], "SetReady", true), "ready");
        await Task.Delay(1200);
        if (capture) await ShootStaticAsync("lobby-two-ready", [Tv, Leader, One(2)]);
        await Try(() => Audit.InvokeAsync(_players[2], "SetReady", true), "ready");
        // Each phone's session is marked, to check after the night that the same one is still in use.
        for (int i = 0; i < 3; i++)
            await _players[i].EvaluateAsync($"() => {{ window.__ttAudit.game.registry.get('session').auditMark = 'p{i}'; }}");

        // The games panel: a custom order, then one game with the final reveal off, then the full night.
        await api.PutSettingsAsync(new { games = new[] { "shout-out", "turing-town" } });
        await Task.Delay(1200);
        if (capture) await ShootStaticAsync("lobby-custom-order", [Tv, Leader]);
        await api.PutSettingsAsync(new { games = new[] { "witty-bits" }, finalReveal = false });
        await Task.Delay(1200);
        if (capture) await ShootStaticAsync("lobby-single-game", [Tv, Leader]);
        // The Saboteur setting next to the final reveal (the widest toggles row), and its line on the phones.
        await api.PutSettingsAsync(new { saboteur = "AiDecides" });
        await Task.Delay(1200);
        if (capture) await ShootStaticAsync("lobby-saboteur", [Tv, Leader]);
        string? gamesEnv = Environment.GetEnvironmentVariable("GAMES");
        await api.PutSettingsAsync(string.IsNullOrEmpty(gamesEnv)
            ? new { games = Array.Empty<string>(), finalReveal = true, saboteur = "Off" }
            : new { games = gamesEnv.Split(','), finalReveal = true, saboteur = "Off" });
        await Task.Delay(1200);
        if (capture) await ShootStaticAsync("lobby-all-ready", [Tv, Leader, One(1)]);

        // ---------------------------------------------------------------- the night
        await Tap(_tv, "Host", "startBtn", touch: false);
        var pending = new List<Task>();
        var occurrences = new Dictionary<string, int>();
        var timings = new List<string>();
        DateTime deadline = DateTime.Now.AddMinutes(40);
        bool started = false;
        while (DateTime.Now < deadline)
        {
            if (!_watch.States.TryTake(out JsonElement s, TimeSpan.FromSeconds(5))) continue;
            string game = s.GetProperty("gameId").GetString()!, stage = s.GetProperty("stage").GetString()!;
            if (stage == "Lobby") { if (started) break; continue; }
            started = true;
            string key = HostWatch.Key(s);
            int occurrence = occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
            Audit.Log($"stage {key} #{occurrence} (stageSeq {s.GetProperty("stageSeq").GetInt64()})");
            pending.Add(Act(0, s));
            pending.Add(Act(1, s));
            if (capture)
            {
                int settle = stage == "Tutorial" ? 4000 : 2500;
                bool typing = (game, stage) is ("turing-town", "Discussion") or ("turing-town", "HotTopic") or ("turing-town", "RapidFire") or ("witty-bits", "Writing");
                pending.Add(Task.Run(async () =>
                {
                    await Task.Delay(settle);
                    await CheckMotionAsync(key);
                    await CaptureStageAsync(s, key, occurrence, typing);
                }));
            }
            else
            {
                pending.Add(Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    await ShootUnpausedAsync(s, key, occurrence);
                    await Task.Delay(1000);
                    await CheckMotionAsync(key);
                }));
            }
        }
        Require(started, "the night started");
        await Task.WhenAll(pending);
        audit.Check(_motion.IsEmpty, capture
            ? $"under reduced motion no animation runs ({string.Join("; ", _motion.Take(5))})"
            : $"with motion on every animation ends within {MotionBudgetMs} ms ({string.Join("; ", _motion.Take(5))})");
        await Task.Delay(3000);
        Require(_watch.Latest.GetProperty("stage").GetString() == "Lobby", "the night ended back in the lobby");
        // Back in the lobby the phones keep the session they had (no second connection), with nothing of the night left.
        var kept = new List<string>();
        for (int i = 0; i < 3; i++)
            kept.Add(await _players[i].EvaluateAsync<string>(
                "() => { const s = window.__ttAudit.game.registry.get('session'); return `${s?.auditMark ?? 'new'}/${s?.joined}/${s?.transcript.length}/${s?.secret ? 'secret' : 'none'}`; }"));
        Require(kept.Select((k, i) => k == $"p{i}/true/0/none").All(ok => ok),
            $"back in the lobby each phone keeps its session, with no chat or secret from the night ({string.Join(", ", kept)})");
        if (capture) await ShootStaticAsync("back-in-lobby", [Tv, Leader]);

        WriteTimings();
        if (capture)
        {
            CheckBuzzer();
            CheckCoverage();
            await WriteSheetsAsync(browser);
        }
        else
        {
            CheckTransitionsAcknowledged();
        }
        await _watch.DisposeAsync();
        return audit.Finish();
    }

    private void Require(bool ok, string what)
    {
        audit.Check(ok, what);
        if (ok) return;
        // The run stops before the console report is written, so say here what the browsers complained about.
        foreach (string line in audit.ConsoleErrors.Distinct()) Audit.Log("console: " + line);
        throw new InvalidOperationException("cannot go on: " + what);
    }

    private static async Task Try(Func<Task> act, string what)
    {
        try { await act(); }
        catch (Exception ex) { Audit.Log($"  {what}: {ex.Message.Split('\n')[0]}"); }
    }

    /// <summary>Taps a canvas object of a scene (by property name) at its centre, as a finger or mouse would.</summary>
    internal static async Task<bool> Tap(IPage page, string scene, string prop, bool touch)
    {
        JsonElement? point = await page.EvaluateAsync<JsonElement?>("""
            ([scene, prop]) => {
                const game = window.__ttAudit?.game;
                const s = game?.scene.getScene(scene);
                const o = s?.[prop];
                if (!o || !s.sys.isActive() || !o.visible) return null;
                const b = o.getBounds();
                const c = document.querySelector('canvas').getBoundingClientRect();
                const sx = c.width / game.scale.width, sy = c.height / game.scale.height;
                return {x: c.left + (b.x + b.width / 2) * sx, y: c.top + (b.y + b.height / 2) * sy};
            }
            """, new[] { scene, prop });
        if (point is not { ValueKind: JsonValueKind.Object } p) return false;
        float x = p.GetProperty("x").GetSingle(), y = p.GetProperty("y").GetSingle();
        if (touch) await page.Touchscreen.TapAsync(x, y);
        else await page.Mouse.ClickAsync(x, y);
        return true;
    }

    // ---------------------------------------------------------------- playing

    private async Task Act(int i, JsonElement s)
    {
        IPage page = _players[i];
        string game = s.GetProperty("gameId").GetString()!, stage = s.GetProperty("stage").GetString()!;
        long stageSeq = s.GetProperty("stageSeq").GetInt64();
        JsonElement d = s.TryGetProperty("data", out JsonElement dd) ? dd : default;
        string text = Texts[(i + 1) % Texts.Length];
        string me = (await Audit.SessionAsync(page))?.YouId ?? "";
        await Task.Delay(800 + i * 400);
        switch (game, stage)
        {
            case ("turing-town", "Onboarding"):
                var answers = d.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("kind").GetString() == "Text"
                    ? new { questionId = q.GetProperty("id").GetString(), text, optionIds = Array.Empty<string>() }
                    : new
                    {
                        questionId = q.GetProperty("id").GetString(), text = "",
                        optionIds = q.GetProperty("options").EnumerateArray().Take(Math.Max(1, q.GetProperty("minSelect").GetInt32()))
                            .Select(o => o.GetProperty("id").GetString()!).ToArray()
                    }).ToArray();
                await Try(() => Audit.ActAsync(page, "onboarding", new { answers }), "onboarding");
                break;
            case ("turing-town", "RapidFire"):
                if (d.TryGetProperty("questions", out JsonElement qs) && qs.ValueKind == JsonValueKind.Array)
                    for (int q = 0; q < qs.GetArrayLength(); q++)
                        await Try(() => Audit.ActAsync(page, "rapid-answer", new { questionId = $"q{q + 1}", text = q % 2 == 0 ? text : Texts[0] }), "rapid");
                break;
            case ("turing-town", "HotTopic"):
                // The long answer, so the hot seat quote on the transition is a long one whenever a human's is drawn.
                await Try(() => Audit.ActAsync(page, "hot-topic", new { text = Texts[1] }), "hot topic");
                break;
            case ("turing-town", "Discussion"):
                string other = await page.EvaluateAsync<string>("(me) => window.__ttAudit.game.registry.get('session').roster.find(p => p.id !== me)?.alias ?? ''", me);
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? $"@{other} what was that answer about?" : text }), "chat");
                await Task.Delay(2500);
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? "ok im suspicious of everyone now" : "lol no" }), "chat");
                await Task.Delay(1500);
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" : "wait what" }), "chat");
                break;
            case ("turing-town", "Voting"):
                string target = await page.EvaluateAsync<string>("(me) => window.__ttAudit.game.registry.get('session').roster.find(p => p.id !== me && p.alive)?.id ?? ''", me);
                await Try(() => Audit.ActAsync(page, "vote", new { target }), "vote");
                break;
            case ("witty-bits", "Writing"):
                foreach (JsonElement a in d.GetProperty("assignments").EnumerateArray())
                    if (a.GetProperty("playerIds").EnumerateArray().Any(x => x.GetString() == me))
                        await Try(() => Audit.ActAsync(page, "answer", new { promptId = a.GetProperty("promptId").GetString(), text = WittyTexts[(i + 1) % WittyTexts.Length] }), "witty answer");
                // A phone shows the chat once its answers are in: a mention, then the long unbroken word, for wrapping.
                string mentioned = await page.EvaluateAsync<string>("(me) => window.__ttAudit.game.registry.get('session').roster.find(p => p.id !== me)?.alias ?? ''", me);
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? $"@{mentioned} did you get a hard one too?" : "mine is so bad lol" }), "witty chat");
                await Task.Delay(1800);
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" : "ok done" }), "witty chat");
                break;
            case ("witty-bits", "Matchup"):
                foreach (JsonElement a in d.GetProperty("answers").EnumerateArray().Where(a => !a.GetProperty("missing").GetBoolean()))
                {
                    try { await Audit.ActAsync(page, "vote", new { answerId = a.GetProperty("id").GetString() }); break; }
                    catch { /* their own answer, or the authors' matchup */ }
                }
                await Try(() => Audit.ActAsync(page, "chat.send", new { text = i == 0 ? "the second one got me" : "no way that wins" }), "witty chat");
                break;
            case ("shout-out", "Categories"):
                string[] ids = d.GetProperty("categories").EnumerateArray().Take(2).Select(x => x.GetProperty("id").GetString()!).ToArray();
                await Try(() => Audit.ActAsync(page, "categories", new { categoryIds = ids }), "categories");
                break;
            case ("shout-out", "Question") when i == 0:
                await BuzzThroughTheScreenAsync(page, s, stageSeq);
                break;
            case ("shout-out", "Buzzed") when i == 0 && d.TryGetProperty("buzzerId", out var buzzer) && buzzer.GetString() == me:
                // After the capture (or at once with no captures), and never into a pause.
                await Audit.WaitAsync(() => Task.FromResult(!capture || _captured.ContainsKey(stageSeq) || _watch.StageSeq != stageSeq), 30000);
                for (int attempt = 0; attempt < 10 && _watch.StageSeq == stageSeq; attempt++)
                {
                    if (_watch.Paused) { await Task.Delay(500); continue; }
                    try { await Audit.ActAsync(page, "answer", new { optionId = "a" }); break; }
                    catch { await Task.Delay(700); }
                }
                break;
        }
    }

    /// <summary>
    /// The leader taps the real BUZZ button once the buzzer opens (the screen object is reused for every question, so this
    /// shows whether it still works on the second and third). A tap that reaches the server changes the status line.
    /// </summary>
    private async Task BuzzThroughTheScreenAsync(IPage page, JsonElement s, long stageSeq)
    {
        if (!s.GetProperty("data").TryGetProperty("buzzOpensAtUtcMs", out JsonElement open)) return;
        bool sent = false;
        for (int attempt = 0; attempt < 12 && _watch.StageSeq == stageSeq && !sent; attempt++)
        {
            long wait = open.GetInt64() - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 400;
            if (wait > 0) await Task.Delay((int)Math.Min(wait, 20000));
            if (_watch.Paused || !await Audit.WaitForSceneAsync(page, "ShoutOutPlayerQuestion", 2000)) { await Task.Delay(500); continue; }
            await Tap(page, "ShoutOutPlayerQuestion", "button", touch: true);
            await Task.Delay(700);
            string status = await page.EvaluateAsync<string>("() => window.__ttAudit.game.scene.getScene('ShoutOutPlayerQuestion')?.statusText?.text ?? ''");
            sent = _watch.StageSeq != stageSeq || (status is not ("Know it? BUZZ!" or "Read the question..." or ""));
            if (!sent) await Task.Delay(1200);
        }
        lock (_buzzes) _buzzes.Add((HostWatch.Key(s), stageSeq, sent));
    }

    // ---------------------------------------------------------------- capturing

    private string NewDir(string label)
    {
        string dir = Path.Combine(audit.Out, $"{Interlocked.Increment(ref _dirSeq):000}-{label}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Lobby and menu moments: nothing to pause, nothing that moves on by itself.</summary>
    private async Task ShootStaticAsync(string label, Target[] targets)
    {
        await _shootLock.WaitAsync();
        try
        {
            string dir = NewDir(label);
            var shots = await ShootAsync(dir, targets);
            foreach (var shot in shots) _captures.Add(shot with { Game = "app", Stage = label });
            Audit.Log($"shot {label}");
        }
        finally { _shootLock.Release(); }
    }

    private async Task<List<Capture>> ShootAsync(string dir, Target[] targets)
    {
        var all = new ConcurrentBag<Capture>();
        await Task.WhenAll(targets.Select(async t =>
        {
            foreach (var (name, w, h) in t.Sizes)
            {
                await t.Page.SetViewportSizeAsync(w, h);
                await Task.Delay(450);
                string file = Path.Combine(dir, $"{t.Client}__{name}.png");
                await t.Page.ScreenshotAsync(new() { Path = file });
                string problems = t.Client == "tv" ? await Audit.GagRoomAsync(t.Page, _gagKey) : await Audit.ReachabilityAsync(t.Page);
                if (problems.Length > 0) Audit.Log($"REACH {Path.GetFileName(dir)} {t.Client} {name}: {problems}");
                all.Add(new Capture("", "", null, 0, 0, 0, t.Client.Replace("-leader", ""), name, Path.GetRelativePath(audit.Out, file), problems));
            }
            await t.Page.SetViewportSizeAsync(t.Home.W, t.Home.H);
            // Let the page lay out at its own size again before the run taps anything on it.
            await Task.Delay(450);
        }));
        return [.. all];
    }

    /// <summary>
    /// Pauses the room on this stage, checks it is still this stage, shoots every client at every viewport (and the
    /// keyboard for typing stages), checks the stage again, and always releases the pause.
    /// </summary>
    private async Task CaptureStageAsync(JsonElement s, string key, int occurrence, bool typing)
    {
        long stageSeq = s.GetProperty("stageSeq").GetInt64();
        string game = s.GetProperty("gameId").GetString()!, stage = s.GetProperty("stage").GetString()!;
        int round = s.GetProperty("round").GetInt32();
        string? beat = key.Contains("-Transition-") ? key.Split("-Transition-")[1].Split("-r")[0] : null;
        string label = occurrence > 1 ? $"{key}-o{occurrence}" : key;

        await _shootLock.WaitAsync();
        bool paused = false;
        string? dir = null;
        try
        {
            if (_watch.StageSeq != stageSeq) { Miss(label, "the stage ended before the pause"); return; }
            try
            {
                await _watch.InvokeAsync("SetPaused", true);
                paused = true;
            }
            catch (Exception ex) { Audit.Log($"  {label}: not pausable ({ex.Message.Split('\n')[0]}), shooting live"); }

            if (paused && !await Audit.WaitAsync(() => Task.FromResult(_watch.Paused && _watch.StageSeq == stageSeq), 3000))
            {
                Miss(label, "the pause landed on another stage");
                return;
            }
            Target[] targets = [Tv, Leader, One(1), One(2)];
            // Every page shows this stage before the shots start.
            foreach (Target t in targets)
                await Audit.WaitAsync(async () => (await Audit.SessionAsync(t.Page))?.StageSeq == stageSeq, 3000);

            dir = NewDir(label);
            var shots = await ShootAsync(dir, targets);
            if (typing) shots.AddRange(await KeyboardAsync(dir));
            if (_watch.StageSeq != stageSeq)
            {
                Directory.Delete(dir, true);
                Miss(label, "the stage changed during the capture");
                return;
            }
            foreach (var shot in shots) _captures.Add(shot with { Game = game, Stage = stage, Beat = beat, Round = round, StageSeq = stageSeq, Occurrence = occurrence });
            _captured[stageSeq] = true;
            Audit.Log($"shot {label}{(paused ? " (paused)" : "")}");
        }
        catch (Exception ex) { Miss(label, ex.Message.Split('\n')[0]); }
        finally
        {
            if (paused)
            {
                try { await _watch.InvokeAsync("SetPaused", false); }
                catch (Exception ex) { Audit.Log($"  resume after {label}: {ex.Message.Split('\n')[0]}"); }
            }
            _shootLock.Release();
        }
    }

    /// <summary>The idle player types with the keyboard up (the visible area shrinks the way phones do), then turns the phone.</summary>
    private async Task<List<Capture>> KeyboardAsync(string dir)
    {
        IPage p = _players[2];
        var shots = new List<Capture>();
        ILocator box = p.Locator("input.tt-input, textarea, .tt-form input, .tt-form textarea").First;
        bool hasBox = await box.CountAsync() > 0;
        if (hasBox)
        {
            await Try(() => box.FocusAsync(), "focus");
            await Try(() => box.FillAsync("typing a reply with the keyboard up"), "type");
        }
        foreach (var (name, w, h) in Audit.KeyboardSizes)
        {
            await p.SetViewportSizeAsync(w, h);
            await Task.Delay(500);
            string file = Path.Combine(dir, $"p2-typing__{name}.png");
            await p.ScreenshotAsync(new() { Path = file });
            string problems = await Audit.ReachabilityAsync(p);
            if (problems.Length > 0) Audit.Log($"REACH {Path.GetFileName(dir)} keyboard {name}: {problems}");
            shots.Add(new Capture("", "", null, 0, 0, 0, "p2-keyboard", name, Path.GetRelativePath(audit.Out, file), problems));
        }
        if (hasBox) await Try(() => box.FillAsync(""), "clear");
        await p.SetViewportSizeAsync(390, 844);
        return shots;
    }

    /// <summary>The plain night: one TV shot shortly after each stage starts, kept only if the stage is still on.</summary>
    // Every animation made through core/ui/motion.js on a page, as JSON: its scene, whether it loops, and its age.
    private const string MotionProbe = @"() => {
        if (!window.__ttAudit) return '[]';
        const now = performance.now();
        return JSON.stringify(window.__ttAudit.game.scene.getScenes(true).flatMap(s => s.tweens.getTweens()
            .filter(t => t.ttMotion)
            .map(t => ({scene: s.scene.key, loop: !!t.ttLoop || t.isInfinite, age: Math.round(now - t.ttBorn)}))));
    }";

    /// <summary>
    /// Under reduced motion there must be no animation at all; with motion on, none that ends on its own may still run
    /// past the budget (loops, such as the drifting characters, do not count).
    /// </summary>
    private async Task CheckMotionAsync(string key)
    {
        foreach ((string who, IPage page) in new[] { ("tv", _tv) }.Concat(_players.Select((p, i) => ($"p{i}", p))))
        {
            string json;
            try { json = await page.EvaluateAsync<string>(MotionProbe); }
            catch (PlaywrightException) { continue; } // the page is between loads
            foreach (JsonElement t in JsonDocument.Parse(json).RootElement.EnumerateArray())
            {
                string scene = t.GetProperty("scene").GetString()!;
                int age = t.GetProperty("age").GetInt32();
                if (capture) _motion.Add($"{key} {who} {scene}");
                else if (!t.GetProperty("loop").GetBoolean() && age > MotionBudgetMs) _motion.Add($"{key} {who} {scene} {age} ms");
            }
        }
    }

    private async Task ShootUnpausedAsync(JsonElement s, string key, int occurrence)
    {
        long stageSeq = s.GetProperty("stageSeq").GetInt64();
        await _shootLock.WaitAsync();
        try
        {
            if (_watch.StageSeq != stageSeq) return;
            string dir = NewDir(occurrence > 1 ? $"{key}-o{occurrence}" : key);
            await _tv.ScreenshotAsync(new() { Path = Path.Combine(dir, "tv__tv-1920x1080.png") });
            if (_watch.StageSeq != stageSeq) Directory.Delete(dir, true);
        }
        finally { _shootLock.Release(); }
    }

    private void Miss(string label, string why)
    {
        _misses.Add($"{label}: {why}");
        Audit.Log($"MISS {label}: {why}");
    }

    // ---------------------------------------------------------------- results

    private void WriteTimings()
    {
        var lines = new List<string>();
        var history = _watch.History.ToList();
        for (int i = 0; i < history.Count; i++)
        {
            var (at, state) = history[i];
            if (i > 0 && history[i - 1].State.GetProperty("stageSeq").GetInt64() == state.GetProperty("stageSeq").GetInt64()) continue;
            int next = history.FindIndex(i + 1, h => h.State.GetProperty("stageSeq").GetInt64() != state.GetProperty("stageSeq").GetInt64());
            double seconds = next < 0 ? 0 : (history[next].At - at).TotalSeconds;
            lines.Add($"{HostWatch.Key(state),-45} stageSeq {state.GetProperty("stageSeq").GetInt64(),4}  {seconds,6:0.0}s");
        }
        audit.WriteReport("timings.txt", lines);
    }

    /// <summary>With no pauses, a transition that runs to the server's cap (15 s here) means the TV never said it was done.</summary>
    private void CheckTransitionsAcknowledged()
    {
        var history = _watch.History.ToList();
        var slow = new List<string>();
        int count = 0;
        for (int i = 0; i < history.Count; i++)
        {
            var state = history[i].State;
            if (state.GetProperty("stage").GetString() != "Transition") continue;
            if (i > 0 && history[i - 1].State.GetProperty("stageSeq").GetInt64() == state.GetProperty("stageSeq").GetInt64()) continue;
            int next = history.FindIndex(i + 1, h => h.State.GetProperty("stageSeq").GetInt64() != state.GetProperty("stageSeq").GetInt64());
            if (next < 0) continue;
            count++;
            double seconds = (history[next].At - history[i].At).TotalSeconds;
            if (seconds >= 14.5) slow.Add($"{HostWatch.Key(state)} {seconds:0.0}s");
        }
        audit.Check(count > 0 && slow.Count == 0, $"the TV acknowledged every transition before the server's cap ({count} transitions{(slow.Count > 0 ? "; ran to the cap: " + string.Join(", ", slow) : "")})");
    }

    private void CheckBuzzer()
    {
        var buzzes = _buzzes.ToList();
        audit.Check(buzzes.Count >= 3 && buzzes.All(b => b.BuzzSent),
            $"the phone's BUZZ button worked in every question ({buzzes.Count(b => b.BuzzSent)}/{buzzes.Count}: {string.Join(", ", buzzes.Select(b => $"{b.Key}={(b.BuzzSent ? "sent" : "dead")}"))})");
    }

    private void CheckCoverage()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "coverage.json")));
        var root = doc.RootElement;
        string[] tv = root.GetProperty("tvViewports").EnumerateArray().Select(v => v.GetString()!).ToArray();
        string[] phone = root.GetProperty("phoneViewports").EnumerateArray().Select(v => v.GetString()!).ToArray();
        string[] keyboard = root.GetProperty("keyboardViewports").EnumerateArray().Select(v => v.GetString()!).ToArray();
        var captures = _captures.ToList();
        var missing = new List<string>();
        foreach (JsonElement row in root.GetProperty("rows").EnumerateArray())
        {
            string game = row.GetProperty("game").GetString()!, stage = row.GetProperty("stage").GetString()!;
            string? beat = row.TryGetProperty("beat", out var b) ? b.GetString() : null;
            int[] rounds = row.TryGetProperty("rounds", out var r) ? r.EnumerateArray().Select(x => x.GetInt32()).ToArray() : [-1];
            var needs = new List<(string Client, string[] Viewports)>();
            foreach (JsonElement c in row.GetProperty("clients").EnumerateArray())
                needs.Add(c.GetString() == "tv" ? ("tv", tv) : ("p0", phone));
            if (row.TryGetProperty("keyboard", out var k) && k.GetBoolean()) needs.Add(("p2-keyboard", keyboard));
            foreach (int round in rounds)
                foreach (var (client, viewports) in needs)
                    foreach (string viewport in viewports)
                        if (!captures.Any(x => x.Game == game && x.Stage == stage && x.Beat == beat && (round < 0 || x.Round == round)
                                && x.Client == client && x.Viewport == viewport))
                            missing.Add($"{game} {stage}{(beat is null ? "" : " " + beat)}{(round < 0 ? "" : $" r{round}")} {client} {viewport}");
        }
        var problems = captures.Where(x => x.Problems.Length > 0).Select(x => $"{x.File}: {x.Problems}").Order().ToList();
        File.WriteAllText(Path.Combine(audit.Out, "manifest.json"), JsonSerializer.Serialize(
            captures.OrderBy(x => x.File), new JsonSerializerOptions(Audit.Json) { WriteIndented = true }));
        audit.WriteReport("missing.txt", missing);
        audit.WriteReport("misses.txt", _misses.Order());
        audit.WriteReport("reachability.txt", problems);
        audit.Check(missing.Count == 0, $"every expected capture is in the manifest ({captures.Count} captures, {missing.Count} missing; see missing.txt, misses.txt)");
        audit.Check(problems.Count == 0, $"every control is reachable at every viewport, and no gag's caption covers a TV button ({problems.Count} captures with problems; see reachability.txt)");
    }

    /// <summary>One contact sheet per captured moment and, with --before, side-by-side sheets against an earlier run.</summary>
    private async Task WriteSheetsAsync(IBrowser browser)
    {
        IPage sheet = await (await browser.NewContextAsync(new() { ViewportSize = new() { Width = 2400, Height = 800 } })).NewPageAsync();
        foreach (string dir in Directory.GetDirectories(audit.Out).Order())
        {
            var html = new StringBuilder("<html><body style='background:#222;color:#eee;font:16px sans-serif;margin:8px'>");
            html.Append($"<h2 style='margin:4px'>{Path.GetFileName(dir)}</h2>");
            foreach (var group in Directory.GetFiles(dir, "*.png").Order().GroupBy(f => Path.GetFileName(f).Split("__")[0]))
            {
                html.Append($"<div style='margin:6px 0'><b>{group.Key}</b><div style='display:flex;flex-wrap:wrap;gap:8px;align-items:flex-start'>");
                foreach (string f in group)
                {
                    string label = Path.GetFileNameWithoutExtension(f).Split("__")[1];
                    string style = group.Key == "tv" ? "width:460px" : "height:420px";
                    html.Append($"<figure style='margin:0'><img style='{style};border:1px solid #666' src='data:image/png;base64,{Convert.ToBase64String(File.ReadAllBytes(f))}'><figcaption>{label}</figcaption></figure>");
                }
                html.Append("</div></div>");
            }
            await sheet.SetContentAsync(html.Append("</body></html>").ToString());
            await sheet.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, $"SHEET-{Path.GetFileName(dir)}.png"), FullPage = true });
        }

        string? beforeDir = audit.Options.Before;
        if (string.IsNullOrEmpty(beforeDir) || !Directory.Exists(beforeDir)) return;
        static string Key(string d) => Path.GetFileName(d)[4..];
        var before = Directory.GetDirectories(beforeDir).GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        string compare = Path.Combine(audit.Out, "compare");
        Directory.CreateDirectory(compare);
        string[] keep = ["tv__tv-1920x1080", "tv__4x3-1024x768", "p0-leader__small-320x568", "p0-leader__iphone14-390x844", "p0-leader__landscape-844x390", "p0-leader__ipad-land-1180x820", "p1__iphone14-390x844", "p2__iphone14-390x844"];
        foreach (string dir in Directory.GetDirectories(audit.Out).Order())
        {
            if (Path.GetFileName(dir) == "compare" || !before.TryGetValue(Key(dir), out string? old)) continue;
            var html = new StringBuilder("<html><body style='background:#222;color:#eee;font:16px sans-serif;margin:8px'>");
            html.Append($"<h2 style='margin:4px'>{Key(dir)}: before (left) / after (right)</h2>");
            int rows = 0;
            foreach (string name in keep)
            {
                string a = Path.Combine(old, name + ".png"), b = Path.Combine(dir, name + ".png");
                if (!File.Exists(a) || !File.Exists(b)) continue;
                rows++;
                string style = name.StartsWith("tv") || name.Contains("land") ? "width:560px" : "height:440px";
                html.Append($"<div style='display:flex;gap:12px;align-items:flex-start;margin:6px 0'><b style='width:170px'>{name}</b>");
                foreach (string f in new[] { a, b })
                    html.Append($"<img style='{style};border:1px solid #666' src='data:image/png;base64,{Convert.ToBase64String(File.ReadAllBytes(f))}'>");
                html.Append("</div>");
            }
            if (rows == 0) continue;
            await sheet.SetContentAsync(html.Append("</body></html>").ToString());
            await sheet.ScreenshotAsync(new() { Path = Path.Combine(compare, $"{Key(dir)}.png"), FullPage = true });
        }
        Audit.Log("before/after sheets written");
    }
}
