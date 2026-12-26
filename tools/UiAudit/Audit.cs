using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Playwright;

namespace UiAudit;

public sealed record Options(string Mode, string Url, bool StartServer, string? Out, string? Channel, string? Before, string Configuration = "Release", string? Only = null)
{
    public static Options? Parse(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith('-')) return null;
        string url = "http://localhost:5299";
        bool start = false;
        string? outDir = null, channel = null, before = null;
        string configuration = "Release";
        string? only = null;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url": url = args[++i]; break;
                case "--start-server": start = true; break;
                case "--out": outDir = args[++i]; break;
                case "--channel": channel = args[++i]; break;
                case "--before": before = args[++i]; break;
                case "--only": only = args[++i]; break;
                case "--configuration": configuration = args[++i]; break;
                default: return null;
            }
        }
        return new Options(args[0], url.TrimEnd('/'), start, outDir, channel, before, configuration, only);
    }

    public static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TuringTown.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Run the tool from inside the TuringTown repository.");
    }
}

/// <summary>Starts the built server with the audit settings (the same ones run-server.sh uses).</summary>
public static class AuditServer
{
    /// <summary>
    /// Short stages so a night fits in a few minutes (the night's own screens cannot be paused, so they last as long as their captures take), scripted bots (no AI calls), and short grace periods so the
    /// scenarios can watch abandoned seats and rooms being cleared.
    /// </summary>
    public static readonly Dictionary<string, string> Settings = new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["Ai__Provider"] = "Scripted",
        ["Storage__ArchiveTranscripts"] = "false",
        ["ContentSafety__Provider"] = "None",
        ["RateLimits__RoomRequestsPerMinute"] = "1000",
        ["Season__Mode"] = "Off",
        ["Game__LobbyDisconnectGraceSeconds"] = "10",
        ["Game__JoinConnectGraceSeconds"] = "8",
        ["Game__HostClaimGraceSeconds"] = "8",
        ["TuringTown__TutorialMaxSeconds"] = "20", ["TuringTown__WritingSeconds"] = "30", ["TuringTown__QuietLineupSeconds"] = "22",
        ["TuringTown__LineupSeconds"] = "22", ["TuringTown__FinalLineupSeconds"] = "22", ["TuringTown__LineupMinSeconds"] = "20",
        ["TuringTown__RevealSeconds"] = "15", ["TuringTown__ResultsSeconds"] = "15",
        ["WittyBits__TutorialMaxSeconds"] = "15", ["WittyBits__PairRounds"] = "1", ["WittyBits__WritingSeconds"] = "22",
        ["WittyBits__LastBitWritingSeconds"] = "22", ["WittyBits__MatchupSeconds"] = "15", ["WittyBits__MatchupResultSeconds"] = "15",
        ["WittyBits__ResultsSeconds"] = "15",
        ["ShoutOut__TutorialMaxSeconds"] = "15", ["ShoutOut__CategoriesSeconds"] = "15", ["ShoutOut__Questions"] = "3",
        ["ShoutOut__DoubleQuestions"] = "1", ["ShoutOut__ReadSeconds"] = "12", ["ShoutOut__BuzzSeconds"] = "15",
        ["ShoutOut__RebuzzSeconds"] = "12", ["ShoutOut__AnswerSeconds"] = "12", ["ShoutOut__RevealSeconds"] = "15",
        ["ShoutOut__ResultsSeconds"] = "15",
        ["GameNight__PlanningMaxSeconds"] = "5", ["GameNight__PlanRevealSeconds"] = "40", ["GameNight__ScoreboardSeconds"] = "40",
        ["GameNight__HighlightsSeconds"] = "40", ["GameNight__FinaleSeconds"] = "40",
    };

    /// <summary>
    /// Shorter still, for <c>smoke</c>: one game in about a minute and a half. Its phones answer and pick at once, so most of
    /// these are only caps.
    /// </summary>
    public static readonly Dictionary<string, string> SmokeSettings = new(Settings)
    {
        ["TuringTown__WritingSeconds"] = "20", ["TuringTown__QuietLineupSeconds"] = "15", ["TuringTown__LineupSeconds"] = "15",
        ["TuringTown__FinalLineupSeconds"] = "15", ["TuringTown__LineupMinSeconds"] = "4", ["TuringTown__RevealSeconds"] = "5",
        ["TuringTown__ResultsSeconds"] = "6", ["GameNight__PlanRevealSeconds"] = "6", ["GameNight__ScoreboardSeconds"] = "5",
        ["GameNight__HighlightsSeconds"] = "5", ["GameNight__FinaleSeconds"] = "5",
    };

    public static async Task<Process> StartAsync(string repo, string url, string logPath, string configuration = "Release",
        IReadOnlyDictionary<string, string>? settings = null)
    {
        string dll = Path.Combine(repo, "bin", configuration, "net11.0", "TuringTown.dll");
        if (!File.Exists(dll)) throw new FileNotFoundException($"Build the server first: dotnet build TuringTown.csproj -c {configuration}", dll);
        if (!File.Exists(Path.Combine(repo, "wwwroot", "index.html"))) throw new FileNotFoundException("Build the game first: cd game && npm run build");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var info = new ProcessStartInfo("dotnet", $"\"{dll}\"") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (key, value) in settings ?? Settings) info.Environment[key] = value;
        info.Environment["ASPNETCORE_URLS"] = url;
        var process = Process.Start(info) ?? throw new InvalidOperationException("could not start the server");
        var log = new StreamWriter(logPath) { AutoFlush = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.WriteLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var http = new HttpClient();
        for (int i = 0; i < 60; i++)
        {
            try
            {
                if ((await http.GetAsync($"{url}/api/test")).IsSuccessStatusCode)
                {
                    Audit.Log($"server up at {url}");
                    return process;
                }
            }
            catch (HttpRequestException) { }
            await Task.Delay(500);
        }
        process.Kill(true);
        throw new TimeoutException("the server did not start; see " + logPath);
    }
}

/// <summary>What every mode shares: the browser, pages that report their errors, and the page hook.</summary>
public sealed class Audit(IPlaywright playwright, Options options, string outDir)
{
    public Options Options { get; } = options;
    public string Out { get; } = outDir;
    public string Url => Options.Url;
    public ConcurrentBag<string> ConsoleErrors { get; } = [];
    public List<string> Failures { get; } = [];
    public List<string> Passes { get; } = [];

    public static readonly (string Name, int W, int H)[] TvSizes =
    [
        ("tv-1920x1080", 1920, 1080), ("laptop-1366x768", 1366, 768), ("mac-1440x900", 1440, 900),
        ("4x3-1024x768", 1024, 768), ("ultrawide-2560x1080", 2560, 1080)
    ];

    public static readonly (string Name, int W, int H)[] PhoneSizes =
    [
        ("small-320x568", 320, 568), ("galaxy-360x740", 360, 740), ("iphoneSE-375x667", 375, 667),
        ("iphone14-390x844", 390, 844), ("pixel7-412x915", 412, 915), ("landscape-844x390", 844, 390),
        ("ipad-768x1024", 768, 1024), ("ipad-land-1180x820", 1180, 820), ("laptop-1440x900", 1440, 900)
    ];

    public static readonly (string Name, int W, int H)[] KeyboardSizes =
    [
        ("kb-portrait-390x470", 390, 470), ("kb-landscape-844x190", 844, 190), ("turned-844x390", 844, 390), ("turned-back-390x844", 390, 844)
    ];

    private static readonly object LogLock = new();

    /// <summary>Console output. Never pass a token here.</summary>
    public static void Log(string message)
    {
        lock (LogLock) Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
    }

    public void Check(bool ok, string what)
    {
        lock (Failures)
        {
            (ok ? Passes : Failures).Add(what);
        }
        Log($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    public Task<IBrowser> LaunchAsync(bool headed = false, bool realBackground = false)
    {
        var launch = new BrowserTypeLaunchOptions { Headless = !headed, Channel = Options.Channel };
        // Playwright turns these off by default, which hides exactly what a background TV tab suffers in real life.
        if (realBackground)
            launch.IgnoreDefaultArgs = ["--disable-background-timer-throttling", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding"];
        return playwright.Chromium.LaunchAsync(launch);
    }

    /// <summary>Pages made from now on ask for reduced motion (capture: still screens, so the shots are stable).</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>A page in its own context (its own storage, like its own device), with errors collected.</summary>
    public async Task<IPage> NewPageAsync(IBrowser browser, string who, int w, int h, bool touch)
    {
        IBrowserContext context = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = w, Height = h },
            HasTouch = touch,
            ReducedMotion = ReduceMotion ? ReducedMotion.Reduce : null,
        });
        return await WatchAsync(await context.NewPageAsync(), who);
    }

    public Task<IPage> WatchAsync(IPage page, string who)
    {
        page.Console += (_, m) => { if (m.Type == "error") ConsoleErrors.Add($"[{who}] {m.Text}"); };
        page.PageError += (_, e) => ConsoleErrors.Add($"[{who}] PAGEERROR {e}");
        return Task.FromResult(page);
    }

    /// <summary>Opens the game with the audit hook on.</summary>
    public Task<IResponse?> OpenAsync(IPage page) => page.GotoAsync($"{Url}/?audit");

    /// <summary>The scenes running on a page (empty before the game exists).</summary>
    public static async Task<string[]> ScenesAsync(IPage page) =>
        await page.EvaluateAsync<string[]>("() => window.__ttAudit ? window.__ttAudit.game.scene.getScenes(true).map(s => s.scene.key) : []");

    public static async Task<bool> WaitForSceneAsync(IPage page, string scene, int timeoutMs = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if ((await ScenesAsync(page)).Contains(scene)) return true;
            await Task.Delay(250);
        }
        return false;
    }

    /// <summary>The page's session, in a form that holds no secret: {joined, link, seq, stageSeq, stage, gameId, closed}.</summary>
    public static async Task<SessionView?> SessionAsync(IPage page)
    {
        var json = await page.EvaluateAsync<JsonElement?>("""
            () => {
                const s = window.__ttAudit?.game.registry.get('session');
                return s ? {joined: !!s.joined, link: s.link, seq: s.state?.seq ?? 0, stageSeq: s.state?.stageSeq ?? 0,
                    stage: s.state?.stage ?? '', gameId: s.state?.gameId ?? '', closed: !!s.closed, rosterSize: s.roster.length,
                    youId: s.you?.id ?? '', youKey: s.youKey ?? '', yourAlias: s.you?.alias ?? ''} : null;
            }
            """);
        return json is { ValueKind: JsonValueKind.Object } j ? j.Deserialize<SessionView>(Json) : null;
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Sends a game action (the hub's Act) through the page's own session, exactly as its screen would: for the stage
    /// the page shows, rejecting with the server's words when it is refused.
    /// </summary>
    public static Task<JsonElement?> ActAsync(IPage page, string action, object payload) =>
        page.EvaluateAsync<JsonElement?>("async ([action, payload]) => { await window.__ttAudit.game.registry.get('session').act(action, payload); return null; }",
            new object[] { action, payload });

    /// <summary>Calls a hub method through the page's own session, exactly as its screen would.</summary>
    public static Task<JsonElement?> InvokeAsync(IPage page, string method, params object?[] args) =>
        page.EvaluateAsync<JsonElement?>("async ([method, args]) => { const r = await window.__ttAudit.game.registry.get('session').invoke(method, ...args); return r ?? null; }",
            new object[] { method, args });

    /// <summary>
    /// Drops the page's connection the way a network loss does: the socket closes and the browser goes offline. The
    /// session sees the close and starts reconnecting (which fails until <see cref="OnlineAsync"/>).
    /// </summary>
    public static async Task DropAsync(IPage page)
    {
        // Block reconnecting first, then close the socket while the network still carries the close (so the server
        // sees the drop at once, as it does when a phone's connection really fails), then go offline.
        await page.Context.RouteAsync(DropPattern, route => route.AbortAsync());
        await page.EvaluateAsync("() => window.__ttAudit.game.registry.get('session')?.connection?.stop()");
        await page.Context.SetOfflineAsync(true);
    }

    private const string DropPattern = "**/hubs/game/negotiate**";

    public static async Task OnlineAsync(IPage page)
    {
        await page.Context.SetOfflineAsync(false);
        await page.Context.UnrouteAsync(DropPattern);
    }

    public static async Task<bool> WaitAsync(Func<Task<bool>> condition, int timeoutMs)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (await condition()) return true;
            await Task.Delay(250);
        }
        return await condition();
    }

    /// <summary>
    /// Every interactive control a player needs must be reachable: each DOM control is scrolled into view and must then be
    /// inside the visible area, be what is under its own centre, and not sit on the pinned actions; each canvas action
    /// button must be visible, inside the visible area, and not under a DOM element. Returns the problems found.
    /// </summary>
    public static Task<string> ReachabilityAsync(IPage page) => page.EvaluateAsync<string>("""
        () => {
            const out = [];
            const vv = window.visualViewport ?? {offsetLeft: 0, offsetTop: 0, width: innerWidth, height: innerHeight};
            const inView = r => r.left >= vv.offsetLeft - 1 && r.top >= vv.offsetTop - 1
                && r.right <= vv.offsetLeft + vv.width + 1 && r.bottom <= vv.offsetTop + vv.height + 1;
            const where = r => `${Math.round(r.left)},${Math.round(r.top)}-${Math.round(r.right)},${Math.round(r.bottom)}`;
            if (document.documentElement.scrollWidth > innerWidth + 1) out.push(`page ${document.documentElement.scrollWidth}px wide in ${innerWidth}`);

            const game = window.__ttAudit?.game;
            const canvasEl = document.querySelector('canvas');
            if (!game || !canvasEl) return out.join('; ');
            const canvas = canvasEl.getBoundingClientRect();
            const sx = canvas.width / game.scale.width, sy = canvas.height / game.scale.height;
            const toCss = b => ({left: canvas.left + b.x * sx, top: canvas.top + b.y * sy, right: canvas.left + (b.x + b.width) * sx, bottom: canvas.top + (b.y + b.height) * sy});
            const overlaps = (a, b) => a.left < b.right - 1 && a.right > b.left + 1 && a.top < b.bottom - 1 && a.bottom > b.top + 1;
            const scene = game.scene.getScenes(true).find(s => Array.isArray(s.actions));
            const band = scene?.actionsBox?.h > 0 ? toCss({x: scene.actionsBox.x, y: scene.actionsBox.y, width: scene.actionsBox.w, height: scene.actionsBox.h}) : null;

            for (const el of document.querySelectorAll('input, textarea, select, button')) {
                let r = el.getBoundingClientRect();
                const style = getComputedStyle(el);
                if (r.width === 0 || r.height === 0 || style.visibility === 'hidden' || style.display === 'none') continue;
                const name = el.tagName.toLowerCase() + (el.className ? '.' + String(el.className).trim().split(/\s+/).join('.') : '');
                el.scrollIntoView({block: 'nearest', inline: 'nearest'});
                r = el.getBoundingClientRect();
                if (!inView(r)) { out.push(`${name} off screen at ${where(r)}`); continue; }
                const hit = document.elementFromPoint((r.left + r.right) / 2, (r.top + r.bottom) / 2);
                if (!hit || !(hit === el || el.contains(hit))) out.push(`${name} covered at ${where(r)} by ${hit ? hit.tagName.toLowerCase() + '.' + hit.className : 'nothing'}`);
                if (band && overlaps(r, band)) out.push(`${name} on the pinned actions at ${where(r)}`);
            }
            for (const button of scene?.actions ?? []) {
                if (!button.visible) continue;
                const r = toCss(button.getBounds());
                const label = button.list?.find(o => o.type === 'Text')?.text ?? 'button';
                if (!inView(r)) { out.push(`action "${label}" off screen at ${where(r)}`); continue; }
                const hit = document.elementFromPoint((r.left + r.right) / 2, (r.top + r.bottom) / 2);
                if (hit !== canvasEl) out.push(`action "${label}" covered by ${hit ? hit.tagName.toLowerCase() + '.' + hit.className : 'nothing'}`);
            }
            return out.join('; ');
        }
        """);

    /// <summary>
    /// On a TV screen that says town-cast gags, a gag's caption must cover no button: the caption of the longest gag
    /// (<paramref name="gagKey"/>) is drawn where the screen puts gags (its <c>gagBottom</c>), measured and taken away
    /// again, and every enabled interactive object under it is a problem. Returns the problems found.
    /// </summary>
    public static Task<string> GagRoomAsync(IPage page, string gagKey) => page.EvaluateAsync<string>("""
        (key) => {
            const game = window.__ttAudit?.game;
            if (!game) return '';
            const out = [];
            const shown = o => { for (let p = o; p; p = p.parentContainer) if (!p.visible || !p.active) return false; return true; };
            const labelOf = o => o.text ?? o.list?.find(c => c.type === 'Text')?.text
                ?? o.parentContainer?.list?.find(c => c.type === 'Text')?.text ?? o.type;
            for (const s of game.scene.getScenes(true)) {
                if (!s.saysGags || typeof s.showLine !== 'function') continue;
                // Leave the caption on screen now alone: showLine would replace it.
                const kept = {caption: s.caption, top: s.narrationTop};
                s.caption = null;
                s.showLine(key, new Promise(() => {}), {bottom: s.gagBottom});
                const top = s.caption.top;
                s.caption.destroy();
                s.caption = kept.caption;
                s.narrationTop = kept.top;
                // A gag's plate spans the TV less 70 px each side (core/ui/Caption.js, FULL_WIDTH).
                const zone = {left: 70, right: game.scale.width - 70, top, bottom: s.gagBottom};
                for (const o of s.input?._list ?? []) {
                    if (!o.input?.enabled || !shown(o)) continue;
                    const b = o.getBounds();
                    if (b.right > zone.left + 1 && b.left < zone.right - 1 && b.bottom > zone.top + 1 && b.top < zone.bottom - 1)
                        out.push(`${s.scene.key}: a gag's caption (y ${Math.round(zone.top)}-${Math.round(zone.bottom)}) covers "${labelOf(o)}" (y ${Math.round(b.top)}-${Math.round(b.bottom)})`);
                }
            }
            return out.join('; ');
        }
        """, gagKey);

    /// <summary>
    /// The town-cast gag with the longest words (so the tallest caption) that a game screen can say: the lobby's gags
    /// are drawn by the lobby itself, apart from the game screens.
    /// </summary>
    public static string LongestGagKey(string repo)
    {
        string src = Path.Combine(repo, "game", "src");
        var lists = Directory.GetFiles(Path.Combine(src, "minigames"), "narration.json", SearchOption.AllDirectories)
            .Append(Path.Combine(src, "narration", "manifest.json"));
        return lists
            .SelectMany(f => JsonDocument.Parse(File.ReadAllText(f)).RootElement.EnumerateArray().Select(e => e.Clone()).ToArray())
            .Where(e => e.TryGetProperty("speaker", out _) && !e.GetProperty("category").GetString()!.StartsWith("lobby_", StringComparison.Ordinal))
            .MaxBy(e => e.GetProperty("transcript").GetString()!.Length)
            .GetProperty("key").GetString()!;
    }

    public void WriteReport(string name, IEnumerable<string> lines) => File.WriteAllLines(Path.Combine(Out, name), lines);

    /// <summary>
    /// Console lines a page logs on purpose while a scenario has cut its network: SignalR reports each failed attempt to
    /// reach the hub, and the browser each request it could not send. Listed apart, never counted as errors.
    /// </summary>
    public bool ExpectOfflineErrors { get; set; }

    /// <summary>
    /// Other console lines a scenario causes on purpose (a refused request it sends to test the answer), each counted
    /// as expected the given number of times.
    /// </summary>
    public Dictionary<string, int> ExpectedConsole { get; } = [];

    private static bool IsOfflineNoise(string line) =>
        line.Contains("Failed to complete negotiation with the server") || line.Contains("Failed to start the connection")
        || line.Contains("ERR_INTERNET_DISCONNECTED") || line.Contains("ERR_FAILED");

    public int Finish()
    {
        if (ExpectOfflineErrors)
        {
            var noise = ConsoleErrors.Where(IsOfflineNoise).ToList();
            WriteReport("console-offline-expected.txt", noise.Distinct().Order());
            var rest = ConsoleErrors.Where(l => !IsOfflineNoise(l)).ToList();
            ConsoleErrors.Clear();
            foreach (string line in rest) ConsoleErrors.Add(line);
            Log($"{noise.Count} console lines from the deliberate offline periods, listed in console-offline-expected.txt");
        }
        if (ExpectedConsole.Count > 0)
        {
            var kept = ConsoleErrors.ToList();
            foreach ((string expected, int times) in ExpectedConsole)
                for (int i = 0; i < times; i++)
                    if (kept.FindIndex(l => l.Contains(expected)) is var at and >= 0) kept.RemoveAt(at);
            ConsoleErrors.Clear();
            foreach (string line in kept) ConsoleErrors.Add(line);
        }
        WriteReport("console-errors.txt", ConsoleErrors.Distinct().Order());
        WriteReport("checks.txt", Passes.Select(p => "PASS " + p).Concat(Failures.Select(f => "FAIL " + f)));
        int errors = ConsoleErrors.Distinct().Count();
        Check(errors == 0, $"no console errors or unhandled rejections ({errors} distinct, see console-errors.txt)");
        return Failures.Count;
    }
}

public sealed record SessionView(bool Joined, string Link, long Seq, long StageSeq, string Stage, string GameId, bool Closed, int RosterSize, string YouId, string YouKey, string YourAlias);

/// <summary>
/// A second host connection that watches the room's state as the server publishes it, and pauses it for captures.
/// The TV page keeps its own connection; the host role is not tied to one connection.
/// </summary>
public sealed class HostWatch : IAsyncDisposable
{
    private readonly HubConnection _hub;
    public BlockingCollection<JsonElement> States { get; } = new();
    public List<(DateTime At, JsonElement State)> History { get; } = [];
    public JsonElement Latest { get; private set; }
    public long StageSeq => Latest.ValueKind == JsonValueKind.Object ? Latest.GetProperty("stageSeq").GetInt64() : 0;
    public bool Paused => Latest.ValueKind == JsonValueKind.Object && Latest.TryGetProperty("pausedAtUtcMs", out var p) && p.ValueKind == JsonValueKind.Number;
    public JsonElement Roster { get; private set; }
    public JsonElement Progress { get; private set; }
    public int RosterCount => Roster.ValueKind == JsonValueKind.Array ? Roster.GetArrayLength() : 0;
    /// <summary>Whether a seat is listed (in the lobby by its anonymous lobby key, in a game by player id).</summary>
    public bool HasSeat(string id) => Roster.ValueKind == JsonValueKind.Array && Roster.EnumerateArray().Any(p => p.GetProperty("id").GetString() == id);

    private HostWatch(HubConnection hub) => _hub = hub;

    public static async Task<HostWatch> ConnectAsync(string url, string roomCode, string hostToken)
    {
        var hub = new HubConnectionBuilder().WithUrl($"{url}/hubs/game").Build();
        var watch = new HostWatch(hub);
        hub.On<JsonElement>("StateChanged", s => watch.Apply(s.Clone()));
        hub.On<JsonElement>("RosterChanged", r => watch.Roster = r.Clone());
        hub.On<JsonElement>("Progress", p => watch.Progress = p.Clone());
        await hub.StartAsync();
        JsonElement joined = await hub.InvokeAsync<JsonElement>("JoinAsHost", roomCode, hostToken);
        watch.Roster = joined.GetProperty("roster").Clone();
        watch.Apply(joined.GetProperty("state").Clone());
        return watch;
    }

    private void Apply(JsonElement state)
    {
        lock (History)
        {
            if (Latest.ValueKind == JsonValueKind.Object && state.GetProperty("seq").GetInt64() <= Latest.GetProperty("seq").GetInt64()) return;
            bool newStage = StageSeq != state.GetProperty("stageSeq").GetInt64();
            Latest = state;
            History.Add((DateTime.UtcNow, state));
            if (newStage) States.Add(state);
        }
    }

    public Task InvokeAsync(string method, params object?[] args) => _hub.InvokeCoreAsync(method, args);

    public async ValueTask DisposeAsync() => await _hub.DisposeAsync();

    public static string Key(JsonElement s)
    {
        string game = s.GetProperty("gameId").GetString()!, stage = s.GetProperty("stage").GetString()!;
        return $"{game}-{stage}-r{s.GetProperty("round").GetInt32()}";
    }
}

/// <summary>Room plumbing over plain HTTP (settings are a host call).</summary>
public sealed class RoomApi(string url, string code, string hostToken)
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(url) };

    public async Task PutSettingsAsync(object body)
    {
        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/room/{code}/settings") { Content = JsonContent.Create(body) };
        put.Headers.Add("X-Host-Token", hostToken);
        var response = await _http.SendAsync(put);
        Audit.Log($"settings {(int)response.StatusCode}");
    }

    public static async Task<bool> RoomExistsAsync(string url, string code)
    {
        using var http = new HttpClient();
        return (await http.GetAsync($"{url}/api/room/{code}")).IsSuccessStatusCode;
    }

    /// <summary>Seats in the room, from the server (a join over HTTP sends no broadcast); -1 if the room is gone.</summary>
    public static async Task<int> PlayerCountAsync(string url, string code)
    {
        using var http = new HttpClient();
        var response = await http.GetAsync($"{url}/api/room/{code}");
        if (!response.IsSuccessStatusCode) return -1;
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("playerCount").GetInt32();
    }
}
