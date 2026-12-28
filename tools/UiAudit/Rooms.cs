using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>Opening a room and joining it through the UI, starting a night, and waiting for one of its stages.</summary>
public static class Rooms
{
    // Only setup, so generous: several pages drawing without a GPU make the next one slow to load on a busy or small machine.
    public const int MenuTimeoutMs = 90000;

    public static async Task<(IPage Tv, string Code, HostWatch Watch, RoomApi Api)> HostAsync(Audit audit, IBrowser browser, string who = "tv", int w = 1280, int h = 720)
    {
        IPage tv = await audit.NewPageAsync(browser, who, w, h, touch: false);
        await audit.OpenAsync(tv);
        if (!await Audit.WaitForSceneAsync(tv, "MainMenu", MenuTimeoutMs)) throw new Exception("the TV did not reach the menu");
        Task<IResponse> created = tv.WaitForResponseAsync(r => r.Url.Contains("/api/room/create"));
        await Night.Tap(tv, "MainMenu", "hostBtn", touch: false);
        JsonElement room = await (await created).JsonAsync() ?? throw new Exception("no room");
        string code = room.GetProperty("roomCode").GetString()!;
        // Held in memory only: never logged or written.
        string hostToken = room.GetProperty("hostToken").GetString()!;
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv))?.Joined == true, 15000);
        return (tv, code, await HostWatch.ConnectAsync(audit.Url, code, hostToken), new RoomApi(audit.Url, code, hostToken));
    }

    public static async Task<IPage> PlayerAsync(Audit audit, IBrowser browser, string who, string code, IBrowserContext? context = null)
    {
        IPage p = context is null ? await audit.NewPageAsync(browser, who, 390, 844, touch: true) : await audit.WatchAsync(await context.NewPageAsync(), who);
        await audit.OpenAsync(p);
        if (!await Audit.WaitForSceneAsync(p, "MainMenu", MenuTimeoutMs)) throw new Exception($"{who} did not reach the menu");
        await Night.Tap(p, "MainMenu", "playerBtn", touch: true);
        if (!await Audit.WaitForSceneAsync(p, "Player")) throw new Exception($"{who} did not open the join form");
        await p.Locator("input").First.FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
        if (!await Audit.WaitAsync(async () => (await Audit.SessionAsync(p))?.Joined == true, 15000)) throw new Exception($"{who} did not join");
        return p;
    }

    /// <summary>Everyone is ready, and the night starts.</summary>
    public static async Task StartAsync(HostWatch watch, params IPage[] players)
    {
        foreach (IPage p in players) await Audit.InvokeAsync(p, "SetReady", true);
        await Task.Delay(800);
        await watch.InvokeAsync("StartGame");
    }

    /// <summary>The state of <paramref name="stage"/> in <paramref name="round"/>, once the server is in it.</summary>
    public static async Task<JsonElement> WaitForStageAsync(HostWatch watch, string stage, int round, int timeoutMs)
    {
        bool Now() => watch.Latest.GetProperty("stage").GetString() == stage && watch.Latest.GetProperty("round").GetInt32() == round;
        if (!await Audit.WaitAsync(() => Task.FromResult(Now()), timeoutMs))
            throw new Exception($"the game never reached {stage} in round {round} (it is in {HostWatch.Key(watch.Latest)})");
        return watch.Latest;
    }
}

/// <summary>What a phone's Lineup shows: whether any card or line says a pick was made, and whether the chat box can be used.</summary>
public sealed record LineupView(bool PickShown, bool ChatReachable);

/// <summary>What is really on a page's screen, read from what it draws rather than from its session.</summary>
public static class Screen
{
    /// <summary>The chat box on a phone (core/ui/PhoneChat.js).</summary>
    public const string ChatInput = "input[aria-label=\"Chat message\"]";

    // Maps a rectangle of the game's canvas to the page.
    private const string ToCss = """
        const game = window.__ttAudit?.game;
        const canvas = document.querySelector('canvas');
        const c = canvas?.getBoundingClientRect();
        const toCss = b => ({left: c.left + b.x * c.width / game.scale.width, top: c.top + b.y * c.height / game.scale.height,
            right: c.left + (b.x + b.width) * c.width / game.scale.width, bottom: c.top + (b.y + b.height) * c.height / game.scale.height});
        """;

    /// <summary>The words a scene draws right now: every visible text, inside containers too.</summary>
    public static Task<string[]> TextsAsync(IPage page, string scene) => page.EvaluateAsync<string[]>("""
        key => {
            const s = window.__ttAudit?.game.scene.getScene(key);
            if (!s?.sys.isActive()) return [];
            const walk = list => list.flatMap(o => !o.visible || o.alpha === 0 ? [] : o.type === 'Text' ? [o.text] : o.list ? walk(o.list) : []);
            return walk(s.children.list).filter(Boolean);
        }
        """, scene);

    public static async Task<bool> ShowsAsync(IPage page, string scene, string words) =>
        (await TextsAsync(page, scene)).Any(t => t.Contains(words, StringComparison.Ordinal));

    /// <summary>Whether the first element for <paramref name="selector"/> is shown and is what a finger at its centre touches.</summary>
    public static Task<bool> ReachableAsync(IPage page, string selector) => page.EvaluateAsync<bool>("""
        selector => {
            const el = document.querySelector(selector);
            if (!el) return false;
            const r = el.getBoundingClientRect();
            if (r.width === 0 || r.height === 0 || getComputedStyle(el).visibility === 'hidden') return false;
            const hit = document.elementFromPoint((r.left + r.right) / 2, (r.top + r.bottom) / 2);
            return hit === el || el.contains(hit);
        }
        """, selector);

    public static async Task<LineupView> LineupAsync(IPage page)
    {
        const string scene = "TuringTownPlayerLineup";
        // A picked card has a thicker outline (core/ui/ChoiceCard.js).
        bool outlined = await page.EvaluateAsync<bool>(
            "key => { const w = (window.__ttAudit?.game.scene.getScene(key)?.cards ?? []).map(c => c.bg?.lineWidth ?? 0); return w.length > 1 && Math.max(...w) > Math.min(...w); }", scene);
        return new LineupView(outlined || await ShowsAsync(page, scene, "marked.") || await ShowsAsync(page, scene, "Locked in!"), await ReachableAsync(page, ChatInput));
    }

    /// <summary>Taps the first card in view on a phone's Lineup that can be tapped (never the player's own). False when there is none.</summary>
    public static async Task<bool> TapCardAsync(IPage page)
    {
        JsonElement? point = await page.EvaluateAsync<JsonElement?>("() => {" + ToCss + """
            const s = game?.scene.getScene('TuringTownPlayerLineup');
            if (!s?.sys.isActive()) return null;
            for (const card of s.cards ?? []) {
                if (!card.bg.input?.enabled) continue;
                const r = toCss(card.getBounds()), x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2;
                const box = toCss({x: s.scroller.box.x, y: s.scroller.box.y, width: s.scroller.box.w, height: s.scroller.box.h});
                if (y > box.top && y < box.bottom && document.elementFromPoint(x, y) === canvas) return {x, y};
            }
            return null;
        }
        """);
        if (point is not { ValueKind: JsonValueKind.Object } p) return false;
        await page.Touchscreen.TapAsync(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle());
        return true;
    }

    /// <summary>Taps the Lock in button on a phone's Lineup. False when it is not there.</summary>
    public static async Task<bool> LockInAsync(IPage page)
    {
        JsonElement? point = await page.EvaluateAsync<JsonElement?>("() => {" + ToCss + """
            const s = game?.scene.getScene('TuringTownPlayerLineup');
            if (!s?.sys.isActive() || !s.lockBtn?.visible) return null;
            const r = toCss(s.lockBtn.getBounds());
            return {x: (r.left + r.right) / 2, y: (r.top + r.bottom) / 2};
        }
        """);
        if (point is not { ValueKind: JsonValueKind.Object } p) return false;
        await page.Touchscreen.TapAsync(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle());
        return true;
    }

    /// <summary>
    /// What covers the secret card on a phone, or "": its title's, text's and button's centres and a grid over the whole card
    /// must all be the canvas.
    /// </summary>
    public static Task<string> OverSecretCardAsync(IPage page) => page.EvaluateAsync<string>("() => {" + ToCss + """
            const s = (game?.scene.getScenes(true) ?? []).find(x => x.secretCard);
            if (!s) return 'no card';
            const {title, text, ok} = s.secretCard;
            const [t, m, b] = [title, text, ok].map(o => toCss(o.getBounds()));
            const centre = r => [(r.left + r.right) / 2, (r.top + r.bottom) / 2];
            const points = [centre(t), centre(m), centre(b)];
            const left = Math.min(t.left, m.left, b.left), right = Math.max(t.right, m.right, b.right);
            for (let i = 0; i <= 4; i++) for (let j = 0; j <= 10; j++) points.push([left + (right - left) * i / 4, t.top + (b.bottom - t.top) * j / 10]);
            const over = points.map(([x, y]) => document.elementFromPoint(x, y)).filter(el => el !== canvas)
                .map(el => el ? el.tagName.toLowerCase() + (el.className ? '.' + el.className : '') : 'off screen');
            return [...new Set(over)].join(', ');
        }
        """);
}
