using System.Text.Json;
using Microsoft.Playwright;

namespace UiAudit;

/// <summary>
/// Screen lifecycle and reconnect scenarios, each checked from both sides: what the page shows and what the server
/// holds. Players drop "off the network" by going offline with their socket closed (see Audit.DropAsync).
/// </summary>
public sealed class Scenarios(Audit audit)
{
    private const string CredentialsKey = "turingtown.player";
    private IBrowser _browser = null!;

    public async Task<int> RunAsync()
    {
        await using IBrowser browser = await audit.LaunchAsync();
        _browser = browser;
        audit.ExpectOfflineErrors = true;
        Audit.Log($"browser {browser.BrowserType.Name} {browser.Version}");

        await Step("join, then Back before the server answers", JoinThenBackAsync);
        await Step("create a room, leave before it exists, host again", CreateThenLeaveAsync);
        await Step("reconnects in the lobby, Quit while reconnecting, lobby grace, tabs and devices", LobbyAsync);
        await Step("reconnects during a game", InGameAsync);
        await Step("the saboteur: one phone told, kept through a refresh, hidden totals, unmasked at the Finale", SaboteurAsync);
        Audit.Log("not tested here: a server restart ends every room (they live in memory), so phones are told the game has ended");
        Audit.Log("not tested here: a room nobody is connected to closes after Game:AbandonedRoomMinutes (10); RoomSweeperTests covers it on a fake clock");
        return audit.Finish();
    }

    private async Task Step(string name, Func<Task> run)
    {
        Audit.Log($"-- {name}");
        try { await run(); }
        catch (Exception ex)
        {
            audit.Check(false, $"{name}: {ex.Message.Split('\n')[0]}");
            File.AppendAllText(Path.Combine(audit.Out, "exceptions.txt"), $"{name}\n{ex}\n\n");
        }
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(IPage Tv, string Code, HostWatch Watch, RoomApi Api)> NewRoomAsync()
    {
        IPage tv = await audit.NewPageAsync(_browser, "tv", 1280, 720, touch: false);
        await audit.OpenAsync(tv);
        if (!await Audit.WaitForSceneAsync(tv, "MainMenu", 30000)) throw new Exception("the TV did not reach the menu");
        Task<IResponse> created = tv.WaitForResponseAsync(r => r.Url.Contains("/api/room/create"));
        await Night.Tap(tv, "MainMenu", "hostBtn", touch: false);
        JsonElement room = await (await created).JsonAsync() ?? throw new Exception("no room");
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv))?.Joined == true, 15000);
        return (tv, code, await HostWatch.ConnectAsync(audit.Url, code, hostToken), new RoomApi(audit.Url, code, hostToken));
    }

    private async Task<IPage> NewPlayerAsync(string who, string code, IBrowserContext? context = null)
    {
        IPage p = context is null ? await audit.NewPageAsync(_browser, who, 390, 844, touch: true) : await audit.WatchAsync(await context.NewPageAsync(), who);
        await audit.OpenAsync(p);
        if (!await Audit.WaitForSceneAsync(p, "MainMenu", 30000)) throw new Exception($"{who} did not reach the menu");
        await Night.Tap(p, "MainMenu", "playerBtn", touch: true);
        if (!await Audit.WaitForSceneAsync(p, "Player")) throw new Exception($"{who} did not open the join form");
        await p.Locator("input").First.FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
        if (!await Audit.WaitAsync(async () => (await Audit.SessionAsync(p))?.Joined == true, 15000)) throw new Exception($"{who} did not join");
        return p;
    }

    private static Task<bool> HasCredentialsAsync(IPage page) =>
        page.EvaluateAsync<bool>($"() => localStorage.getItem('{CredentialsKey}') !== null");

    private static Task<string> MenuNoticeAsync(IPage page) =>
        page.EvaluateAsync<string>("() => window.__ttAudit?.game.scene.getScene('MainMenu')?.notice?.text ?? ''");

    private static async Task<bool> OnMenuAsync(IPage page) => (await Audit.ScenesAsync(page)).Contains("MainMenu");

    // ---------------------------------------------------------------- lifecycle

    /// <summary>A join reply that arrives after the player went Back: no lobby, no saved seat, and the server frees the seat.</summary>
    private async Task JoinThenBackAsync()
    {
        var (tv, code, watch, _) = await NewRoomAsync();
        IPage p = await audit.NewPageAsync(_browser, "late", 390, 844, touch: true);
        var hold = new TaskCompletionSource();
        var hit = new TaskCompletionSource();
        await p.RouteAsync("**/api/room/join", async route =>
        {
            hit.TrySetResult();
            await hold.Task;
            await route.ContinueAsync();
        });
        await audit.OpenAsync(p);
        await Audit.WaitForSceneAsync(p, "MainMenu", 30000);
        await Night.Tap(p, "MainMenu", "playerBtn", touch: true);
        await Audit.WaitForSceneAsync(p, "Player");
        await p.Locator("input").First.FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
        await hit.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Night.Tap(p, "Player", "quitBtn", touch: true);
        await Audit.WaitForSceneAsync(p, "MainMenu");
        int seatsWhileHeld = await RoomApi.PlayerCountAsync(audit.Url, code);
        hold.SetResult();
        await Task.Delay(2500);

        string[] scenes = await Audit.ScenesAsync(p);
        audit.Check(scenes.Contains("MainMenu") && !scenes.Contains("PlayerLobby"), $"a late join reply does not open the lobby (scenes: {string.Join(",", scenes)})");
        audit.Check(!await HasCredentialsAsync(p), "a late join reply does not save the seat");
        bool seated = await RoomApi.PlayerCountAsync(audit.Url, code) == 1;
        bool freed = await Audit.WaitAsync(async () => await RoomApi.PlayerCountAsync(audit.Url, code) == 0, 15000);
        audit.Check(seated && freed, $"the server frees a seat nobody connects to (seats while held {seatsWhileHeld}, after the reply 1: {seated}, freed: {freed})");
        await watch.DisposeAsync();
        await tv.Context.CloseAsync();
        await p.Context.CloseAsync();
    }

    /// <summary>A room created for a TV that already left is never claimed and goes away; hosting again gives one live room.</summary>
    private async Task CreateThenLeaveAsync()
    {
        IPage tv = await audit.NewPageAsync(_browser, "tv-late", 1280, 720, touch: false);
        var hold = new TaskCompletionSource();
        var firstReply = new TaskCompletionSource<string>();
        int creates = 0;
        await tv.RouteAsync("**/api/room/create", async route =>
        {
            if (Interlocked.Increment(ref creates) == 1)
            {
                await hold.Task;
                var response = await route.FetchAsync();
                JsonElement body = await response.JsonAsync() ?? default;
                firstReply.TrySetResult(body.GetProperty("roomCode").GetString()!);
                await route.FulfillAsync(new() { Response = response });
            }
            else await route.ContinueAsync();
        });
        await audit.OpenAsync(tv);
        await Audit.WaitForSceneAsync(tv, "MainMenu", 30000);
        await Night.Tap(tv, "MainMenu", "hostBtn", touch: false);
        await Audit.WaitForSceneAsync(tv, "Host");
        // Leave the lobby the way the Quit button does when there is no room yet.
        await tv.EvaluateAsync("() => { const g = window.__ttAudit.game; g.scene.getScenes(true).forEach(s => g.scene.stop(s.scene.key)); g.scene.start('MainMenu'); }");
        await Audit.WaitForSceneAsync(tv, "MainMenu");
        hold.SetResult();
        string first = await firstReply.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(1000);
        await Night.Tap(tv, "MainMenu", "hostBtn", touch: false);
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv))?.Joined == true, 15000);
        string current = await tv.EvaluateAsync<string>("() => window.__ttAudit.game.registry.get('session')?.roomCode ?? ''");

        audit.Check(current.Length > 0 && current != first, "hosting again opens a new room, not the one created after leaving");
        bool gone = await Audit.WaitAsync(async () => !await RoomApi.RoomExistsAsync(audit.Url, first), 20000);
        audit.Check(gone, "the server drops a room no TV ever claimed");
        audit.Check(await RoomApi.RoomExistsAsync(audit.Url, current), "the TV's own room stays");
        await tv.Context.CloseAsync();
    }

    // ---------------------------------------------------------------- the lobby

    private async Task LobbyAsync()
    {
        var (tv, code, watch, _) = await NewRoomAsync();
        IPage p0 = await NewPlayerAsync("p0", code);
        IPage p1 = await NewPlayerAsync("p1", code);
        string p1Id = (await Audit.SessionAsync(p1))!.YouId;

        // Three drops in a row: back in the same seat each time, never a second seat.
        bool allBack = true;
        for (int i = 0; i < 3; i++)
        {
            await Audit.DropAsync(p1);
            await Task.Delay(1500);
            bool down = (await Audit.SessionAsync(p1))?.Joined == false;
            await Audit.OnlineAsync(p1);
            bool back = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p1))?.Joined == true, 20000);
            allBack &= down && back;
        }
        var after = await Audit.SessionAsync(p1);
        audit.Check(allBack && after?.YouId == p1Id && watch.RosterCount == 2, $"three drops in a row: back in the same seat each time, still 2 seats (seats {watch.RosterCount})");

        // Nothing is sent while down: a call fails at once instead of waiting to be replayed.
        await Audit.DropAsync(p1);
        await Task.Delay(800);
        string refusal = "";
        var started = DateTime.UtcNow;
        try { await Audit.InvokeAsync(p1, "SetReady", true); }
        catch (PlaywrightException ex) { refusal = ex.Message; }
        audit.Check(refusal.Contains("Reconnecting") && DateTime.UtcNow - started < TimeSpan.FromSeconds(2), "while the connection is down a tap fails at once (\"Reconnecting...\"), nothing is queued");
        bool banner = await p1.EvaluateAsync<bool>("() => !!document.querySelector('.tt-link-banner')");
        audit.Check(banner, "the Reconnecting banner shows while the connection is down");

        // Quit while reconnecting: back to the menu for good, the seat forgotten, nothing reconnects afterwards.
        await Night.Tap(p1, "PlayerLobby", "quitBtn", touch: true);
        await Audit.WaitForSceneAsync(p1, "MainMenu");
        await Audit.OnlineAsync(p1);
        await Task.Delay(6000);
        bool stayed = await OnMenuAsync(p1) && await p1.EvaluateAsync<bool>("() => !window.__ttAudit.game.registry.get('session')");
        audit.Check(stayed && !await HasCredentialsAsync(p1), "Quit while reconnecting leaves for good: menu, no session, seat forgotten");
        bool banner2 = await p1.EvaluateAsync<bool>("() => !!document.querySelector('.tt-link-banner')");
        audit.Check(!banner2, "the banner goes away with the session");

        // Double Quit sends one LeaveRoom.
        IPage p2 = await NewPlayerAsync("p2", code);
        string p2Key = (await Audit.SessionAsync(p2))!.YouKey;
        int leaves = 0;
        p2.WebSocket += (_, ws) => ws.FrameSent += (_, f) => { if (f.Text?.Contains("\"LeaveRoom\"") == true) Interlocked.Increment(ref leaves); };
        // The socket listener only sees sockets opened after it is added, so reconnect once to watch the new one.
        await Audit.DropAsync(p2);
        await Audit.OnlineAsync(p2);
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p2))?.Joined == true, 20000);
        await Night.Tap(p2, "PlayerLobby", "quitBtn", touch: true);
        await Night.Tap(p2, "PlayerLobby", "quitBtn", touch: true);
        await p2.Keyboard.PressAsync("Escape");
        await Audit.WaitForSceneAsync(p2, "MainMenu");
        await Task.Delay(2000);
        audit.Check(leaves == 1 && !watch.HasSeat(p2Key), $"Quit pressed twice (and ESC) leaves once ({leaves} LeaveRoom sent, seat gone: {!watch.HasSeat(p2Key)})");

        // Lobby grace: off the network longer than the lobby keeps a seat. Coming back is refused for good.
        IPage p3 = await NewPlayerAsync("p3", code);
        string p3Key = (await Audit.SessionAsync(p3))!.YouKey;
        await Audit.DropAsync(p3);
        bool cleared = await Audit.WaitAsync(() => Task.FromResult(!watch.HasSeat(p3Key)), 25000);
        await Audit.OnlineAsync(p3);
        bool toMenu = await Audit.WaitForSceneAsync(p3, "MainMenu", 25000);
        string notice = toMenu ? await MenuNoticeAsync(p3) : "";
        audit.Check(cleared && toMenu && notice.Contains("no longer available") && !await HasCredentialsAsync(p3),
            $"past the lobby grace the seat is gone: the phone goes to the menu with a note and forgets the seat (note: \"{notice}\")");

        // A second tab on the same device: it does not take the seat while the first tab plays.
        IPage p0Tab2 = await audit.WatchAsync(await p0.Context.NewPageAsync(), "p0-tab2");
        await audit.OpenAsync(p0Tab2);
        await Audit.WaitAsync(async () => (await Audit.ScenesAsync(p0Tab2)).Length > 0 && !(await Audit.ScenesAsync(p0Tab2)).Contains("Preloader"), 30000);
        await Task.Delay(1500);
        string[] tab2Scenes = await Audit.ScenesAsync(p0Tab2);
        audit.Check(tab2Scenes.Contains("MainMenu") && (await Audit.SessionAsync(p0))?.Joined == true,
            $"a second tab does not take the seat from a tab that is playing (second tab: {string.Join(",", tab2Scenes)})");
        await p0Tab2.CloseAsync();

        // Another device with the same seat takes it over; the first is told, stops, and does not take it back.
        string p0Key = (await Audit.SessionAsync(p0))!.YouKey;
        int seats = watch.RosterCount;
        string saved = await p0.EvaluateAsync<string>($"() => localStorage.getItem('{CredentialsKey}')");
        IBrowserContext other = await _browser.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 }, HasTouch = true });
        // The copy stays in memory and in that browser profile only. tabSeenAt 0: as if that device had it last.
        string copied = JsonSerializer.Serialize(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(saved)!
            .Where(kv => kv.Key != "tabSeenAt" && kv.Key != "tabId").ToDictionary(kv => kv.Key, kv => (object)kv.Value));
        await other.AddInitScriptAsync($"if (!sessionStorage.getItem('seeded')) {{ sessionStorage.setItem('seeded', '1'); localStorage.setItem('{CredentialsKey}', {JsonSerializer.Serialize(copied)}); }}");
        IPage p0Other = await audit.WatchAsync(await other.NewPageAsync(), "p0-other-device");
        await audit.OpenAsync(p0Other);
        bool otherJoined = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0Other))?.Joined == true, 30000);
        bool firstStopped = await Audit.WaitForSceneAsync(p0, "MainMenu", 10000);
        string takenNotice = firstStopped ? await MenuNoticeAsync(p0) : "";
        await Task.Delay(10000);
        bool noLoop = await OnMenuAsync(p0) && (await Audit.SessionAsync(p0Other))?.Joined == true;
        audit.Check(otherJoined && firstStopped && takenNotice.Contains("another screen") && noLoop && watch.RosterCount == seats && watch.HasSeat(p0Key),
            $"another device takes the seat: the first stops with a note and does not take it back (note: \"{takenNotice}\", seats {watch.RosterCount})");

        await watch.DisposeAsync();
        foreach (var ctx in new[] { tv.Context, p0.Context, p1.Context, p2.Context, p3.Context, other }) await ctx.CloseAsync();
    }

    // ---------------------------------------------------------------- during a game

    private async Task InGameAsync()
    {
        var (tv, code, watch, api) = await NewRoomAsync();
        IPage p0 = await NewPlayerAsync("p0", code);
        IPage p1 = await NewPlayerAsync("p1", code);
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = true });
        foreach (IPage p in new[] { p0, p1 }) await Audit.InvokeAsync(p, "SetReady", true);
        await Task.Delay(800);
        await watch.InvokeAsync("StartGame");
        bool onboarding = await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() == "Onboarding"), 90000);
        if (!onboarding) throw new Exception("the game never reached Onboarding");
        long onboardingSeq = watch.StageSeq;
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0))?.StageSeq == onboardingSeq, 10000);
        string p0Id = (await Audit.SessionAsync(p0))!.YouId;

        // Off the network in the middle of filling in the form: the send fails at once; back online it sends once.
        await Audit.DropAsync(p0);
        await Task.Delay(800);
        JsonElement questions = watch.Latest.GetProperty("data").GetProperty("questions");
        object[] answers = questions.EnumerateArray().Select(q => (object)(q.GetProperty("kind").GetString() == "Text"
            ? new { questionId = q.GetProperty("id").GetString(), text = "tacos", optionIds = Array.Empty<string>() }
            : new { questionId = q.GetProperty("id").GetString(), text = "", optionIds = q.GetProperty("options").EnumerateArray().Take(Math.Max(1, q.GetProperty("minSelect").GetInt32())).Select(o => o.GetProperty("id").GetString()!).ToArray() })).ToArray();
        string refusal = "";
        try { await Audit.ActAsync(p0, "onboarding", new { answers }); }
        catch (PlaywrightException ex) { refusal = ex.Message; }
        audit.Check(refusal.Contains("Reconnecting"), "a submission while offline is refused at once, not queued");
        await Audit.OnlineAsync(p0);
        bool back = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0)) is { Joined: true } v && v.StageSeq == onboardingSeq, 20000);
        await Audit.ActAsync(p0, "onboarding", new { answers });
        // The reply to a submission can be lost; sending it again (here on purpose) must not count twice.
        await Audit.ActAsync(p0, "onboarding", new { answers });
        await Task.Delay(800);
        int done = watch.Progress.ValueKind == JsonValueKind.Object ? watch.Progress.GetProperty("done").GetInt32() : -1;
        int total = watch.Progress.ValueKind == JsonValueKind.Object ? watch.Progress.GetProperty("total").GetInt32() : -1;
        int bots = total - 2;
        audit.Check(back && done == bots + 1, $"back online: same stage, and a form sent twice counts once (done {done} of {total}, {bots} bots)");

        // Dropping again after sending: the rejoined phone shows it already answered (from the server, not memory).
        await Audit.DropAsync(p0);
        await Task.Delay(1000);
        await Audit.OnlineAsync(p0);
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0))?.Joined == true, 20000);
        // Held on this stage while the page reloads (joining works while paused).
        if (watch.StageSeq != onboardingSeq) throw new Exception("Onboarding ended before the refresh check");
        await watch.InvokeAsync("SetPaused", true);
        try
        {
            await p0.ReloadAsync();
            bool waiting = await Audit.WaitAsync(() => p0.EvaluateAsync<bool>(
                "() => { const s = window.__ttAudit?.game.scene.getScene('TuringTownPlayerOnboarding'); return !!s?.sys.isActive() && s.submitted === true && !s.form; }"), 30000);
            audit.Check(waiting && watch.StageSeq == onboardingSeq, "a refreshed phone that already sent its form is shown as waiting, not the form again");
        }
        finally { await watch.InvokeAsync("SetPaused", false); }

        // Off the network for a minute across several stages, then back: the current stage, the same seat.
        long before = watch.StageSeq;
        await Audit.DropAsync(p1);
        await Task.Delay(60000);
        long during = watch.StageSeq;
        await Audit.OnlineAsync(p1);
        bool caughtUp = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p1)) is { Joined: true } v && v.StageSeq == watch.StageSeq, 25000);
        string stage = watch.Latest.GetProperty("stage").GetString()!;
        bool onScreen = await Audit.WaitAsync(async () => (await Audit.ScenesAsync(p1)).Any(s => s.EndsWith(stage)), 10000);
        audit.Check(during > before && caughtUp && onScreen, $"a minute offline across {during - before} stages: back on the current stage ({stage}) in the same seat");

        // Closing the page and opening the site again goes straight back into the game.
        IBrowserContext p0Context = p0.Context;
        await p0.CloseAsync(new() { RunBeforeUnload = true });
        await Audit.WaitAsync(() => Task.FromResult(p0.IsClosed), 5000);
        await Task.Delay(500);
        IPage reopened = await audit.WatchAsync(await p0Context.NewPageAsync(), "p0-reopened");
        var reopenClock = System.Diagnostics.Stopwatch.StartNew();
        await audit.OpenAsync(reopened);
        bool rejoined = await Audit.WaitAsync(async () => (await Audit.SessionAsync(reopened)) is { Joined: true } v && v.YouId == p0Id, 40000);
        double reopenSeconds = reopenClock.Elapsed.TotalSeconds;
        bool inGame = rejoined && await Audit.WaitAsync(async () => (await Audit.ScenesAsync(reopened)).Any(s => s.StartsWith("TuringTownPlayer")), 10000);
        audit.Check(rejoined && inGame, $"closing the page and opening the site again goes back into the same seat in the game (joined after {reopenSeconds:0.0} s)");

        // Starting up while the game server cannot be reached: it keeps trying, keeps the seat, and gets in once it can.
        await reopened.CloseAsync(new() { RunBeforeUnload = true });
        await Audit.WaitAsync(() => Task.FromResult(reopened.IsClosed), 5000);
        await Task.Delay(500);
        await p0Context.RouteAsync("**/hubs/game/**", route => route.AbortAsync());
        IPage offlineStart = await audit.WatchAsync(await p0Context.NewPageAsync(), "p0-offline-start");
        await audit.OpenAsync(offlineStart);
        await Audit.WaitForSceneAsync(offlineStart, "PlayerLobby", 30000);
        await Task.Delay(6000);
        bool waitingToJoin = (await Audit.SessionAsync(offlineStart))?.Joined == false && await HasCredentialsAsync(offlineStart);
        await p0Context.UnrouteAsync("**/hubs/game/**");
        bool joinedLate = await Audit.WaitAsync(async () => (await Audit.SessionAsync(offlineStart))?.Joined == true, 30000);
        audit.Check(waitingToJoin && joinedLate, "starting while the server cannot be reached keeps trying (and the seat), then joins");

        // Quit during the game, then join the same room again: back into the same seat (the server kept it).
        string p1Id = (await Audit.SessionAsync(p1))!.YouId;
        string playing = (await Audit.ScenesAsync(p1)).First(s => s.StartsWith("TuringTownPlayer"));
        await Night.Tap(p1, playing, "quitBtn", touch: true);
        bool quit = await Audit.WaitAsync(() => OnMenuAsync(p1), 10000) && !await HasCredentialsAsync(p1);
        await Night.Tap(p1, "MainMenu", "playerBtn", touch: true);
        await Audit.WaitForSceneAsync(p1, "Player");
        string offered = await p1.Locator("input").First.InputValueAsync();
        // Joining a game that has started is refused (409) before the phone goes back into its kept seat.
        audit.ExpectedConsole["status of 409 (Conflict)"] = 1;
        await Night.Tap(p1, "Player", "joinBtn", touch: true);
        bool sameSeat = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p1)) is { Joined: true } v && v.YouId == p1Id, 20000);
        string status = sameSeat ? "" : await p1.EvaluateAsync<string>("() => window.__ttAudit?.game.scene.getScene('Player')?.statusText?.text ?? ''");
        bool backInGame = sameSeat && await Audit.WaitAsync(async () => (await Audit.ScenesAsync(p1)).Any(s => s.StartsWith("TuringTownPlayer")), 10000);
        audit.Check(quit && offered == code && backInGame,
            $"Quit during a game, then Join the same room: back in the same seat (menu after quit: {quit}, code offered: {offered == code}, same seat: {sameSeat}{(status == "" ? "" : $", form says: {status}")})");

        // A refreshed TV goes back into its room, on the game's current screen (not a new room).
        await tv.ReloadAsync();
        bool tvBack = await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv)) is { Joined: true } && (await Audit.ScenesAsync(tv)).Any(s => s.StartsWith("TuringTownHost") || s.StartsWith("GameNightHost")), 40000);
        string tvRoom = await tv.EvaluateAsync<string>("() => window.__ttAudit?.game.registry.get('session')?.roomCode ?? ''");
        audit.Check(tvBack && tvRoom == code, $"a refreshed TV goes back into its room on the game's screen (back: {tvBack}, same room: {tvRoom == code})");

        // ESC on the TV during the game asks first; Cancel keeps the room and the game going.
        long seqBeforeEsc = watch.StageSeq;
        string tvScreen = (await Audit.ScenesAsync(tv)).First(s => s.StartsWith("TuringTownHost") || s.StartsWith("GameNightHost"));
        await tv.Keyboard.PressAsync("Escape");
        bool asked = await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Contains("QuitConfirm"), 5000);
        await Night.Tap(tv, "QuitConfirm", "cancelBtn", touch: false);
        bool closedDialog = await Audit.WaitAsync(async () => !(await Audit.ScenesAsync(tv)).Contains("QuitConfirm"), 5000);
        bool stillOn = (await Audit.SessionAsync(tv)) is { Joined: true, Closed: false } && watch.StageSeq >= seqBeforeEsc;
        audit.Check(asked && closedDialog && stillOn, $"ESC on the TV during a game asks first, and Cancel keeps the game going (asked: {asked}, cancelled: {closedDialog}, still on: {stillOn}, on {tvScreen})");

        // The night still finishes.
        bool finished = await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() is "Results" or "Finale" or "Lobby"), 400000);
        audit.Check(finished, "the game still reaches its results");

        // Quit again while the night is still on, then the TV closes the room: the form says so and stops offering it.
        if (watch.Latest.GetProperty("stage").GetString() != "Lobby")
        {
            string screen = (await Audit.ScenesAsync(p1)).First(s => s.StartsWith("TuringTownPlayer") || s.StartsWith("GameNightPlayer"));
            await Night.Tap(p1, screen, "quitBtn", touch: true);
            await Audit.WaitAsync(() => OnMenuAsync(p1), 10000);
            // The TV quits through its dialog: the room closes for everyone.
            string tvNow = (await Audit.ScenesAsync(tv)).First(s => s.StartsWith("TuringTownHost") || s.StartsWith("GameNightHost"));
            await tv.Keyboard.PressAsync("Escape");
            await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Contains("QuitConfirm"), 5000);
            await Night.Tap(tv, "QuitConfirm", "quitBtn", touch: false);
            bool tvLeft = await Audit.WaitAsync(() => OnMenuAsync(tv), 10000);
            audit.Check(tvLeft, $"Quit in the TV's dialog during a game closes the room and goes to the menu (from {tvNow})");
            await Task.Delay(500);
            await Night.Tap(p1, "MainMenu", "playerBtn", touch: true);
            await Audit.WaitForSceneAsync(p1, "Player");
            bool stillOffered = await p1.Locator("input").First.InputValueAsync() == code;
            // The room is gone, so the join is refused (404) before the form forgets it.
            audit.ExpectedConsole["status of 404 (Not Found)"] = 1;
            await Night.Tap(p1, "Player", "joinBtn", touch: true);
            bool said = await Audit.WaitAsync(() => p1.EvaluateAsync<bool>("() => window.__ttAudit?.game.scene.getScene('Player')?.statusText?.text === 'That game has ended.'"), 10000);
            await Night.Tap(p1, "Player", "quitBtn", touch: true);
            await Audit.WaitAsync(() => OnMenuAsync(p1), 10000);
            await Night.Tap(p1, "MainMenu", "playerBtn", touch: true);
            await Audit.WaitForSceneAsync(p1, "Player");
            await Task.Delay(300);
            bool forgotten = await p1.Locator("input").First.InputValueAsync() == "";
            audit.Check(stillOffered && said && forgotten,
                $"a quit game whose room is closed: the form says it has ended and stops offering it (offered first: {stillOffered}, said: {said}, forgotten: {forgotten})");
        }
        else Audit.Log("skipped: the room was back in the lobby before the quit-then-closed check");
        await watch.DisposeAsync();
        foreach (var ctx in new[] { tv.Context, p0Context, p1.Context }) await ctx.CloseAsync();
    }

    // ---------------------------------------------------------------- the saboteur

    private static Task<string> SecretKindAsync(IPage page) =>
        page.EvaluateAsync<string>("() => window.__ttAudit?.game.registry.get('session')?.secret?.kind ?? ''");

    /// <summary>The player screen showing the secret card (or its pill), if any: what the phone actually draws.</summary>
    private static Task<string> SecretShownAsync(IPage page) => page.EvaluateAsync<string>("""
        () => {
            const game = window.__ttAudit?.game;
            for (const s of game?.scene.getScenes(true) ?? []) {
                if (s.secretCard) return 'card';
                if (s.secretPill?.visible && s.secretPill.text) return 'pill';
            }
            return '';
        }
        """);

    private static async Task<bool> DismissSecretAsync(IPage page)
    {
        JsonElement? point = await page.EvaluateAsync<JsonElement?>("""
            () => {
                const game = window.__ttAudit?.game;
                const s = (game?.scene.getScenes(true) ?? []).find(x => x.secretCard);
                if (!s) return null;
                const b = s.secretCard.ok.getBounds();
                const c = document.querySelector('canvas').getBoundingClientRect();
                const sx = c.width / game.scale.width, sy = c.height / game.scale.height;
                return {x: c.left + (b.x + b.width / 2) * sx, y: c.top + (b.y + b.height / 2) * sy};
            }
            """);
        if (point is not { ValueKind: JsonValueKind.Object } p) return false;
        await page.Touchscreen.TapAsync(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle());
        return true;
    }

    private async Task SaboteurAsync()
    {
        var (tv, code, watch, api) = await NewRoomAsync();
        var phones = new List<IPage>();
        for (int i = 0; i < 4; i++) phones.Add(await NewPlayerAsync($"s{i}", code));
        // One game with the final reveal on: the shortest night that still has a Finale (a saboteur needs one).
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = true, saboteur = "On" });
        foreach (IPage p in phones) await Audit.InvokeAsync(p, "SetReady", true);
        await Task.Delay(800);
        await watch.InvokeAsync("StartGame");

        // Exactly one phone is told, and it draws the card.
        bool told = await Audit.WaitAsync(async () => (await Task.WhenAll(phones.Select(SecretKindAsync))).Count(k => k == "saboteur") == 1, 60000);
        string[] kinds = await Task.WhenAll(phones.Select(SecretKindAsync));
        int count = kinds.Count(k => k == "saboteur");
        audit.Check(told && count == 1 && kinds.Count(k => k != "") == 1, $"exactly one of four phones is told it is the saboteur (told: {count}, any secret: {kinds.Count(k => k != "")})");
        if (count != 1) throw new Exception("no single saboteur to follow");
        IPage sab = phones[Array.IndexOf(kinds, "saboteur")];
        bool card = await Audit.WaitAsync(async () => await SecretShownAsync(sab) == "card", 15000);
        Directory.CreateDirectory(Path.Combine(audit.Out, "saboteur"));
        await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", "card.png") });
        bool othersBlank = (await Task.WhenAll(phones.Where(p => p != sab).Select(SecretShownAsync))).All(s => s == "");
        audit.Check(card && othersBlank, $"the saboteur's phone shows the card, the others show nothing (card: {card}, others blank: {othersBlank})");

        // Dismissed, it becomes the gold pill; a refresh tells the phone again and keeps the pill, not the card.
        bool dismissed = await DismissSecretAsync(sab);
        bool pill = dismissed && await Audit.WaitAsync(async () => await SecretShownAsync(sab) == "pill", 10000);
        await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", "pill.png") });
        await sab.ReloadAsync();
        bool rejoined = await Audit.WaitAsync(async () => (await Audit.SessionAsync(sab))?.Joined == true && await SecretKindAsync(sab) == "saboteur", 40000);
        bool shownAgain = rejoined && await Audit.WaitAsync(async () => await SecretShownAsync(sab) != "", 15000);
        string after = await SecretShownAsync(sab);
        await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", "after-refresh.png") });
        audit.Check(pill && rejoined && shownAgain, $"dismissed, the card becomes the pill; a refreshed phone is told again (pill: {pill}, rejoined: {rejoined}, shows: {after})");

        // No published state names the saboteur or shows team totals before the Finale.
        bool finale = await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() is "Finale" or "Lobby"), 600000);
        var before = watch.History.Select(h => h.State).TakeWhile(s => s.GetProperty("stage").GetString() != "Finale").ToList();
        bool quiet = before.All(s => !s.GetRawText().Contains("\"saboteur\":true"));
        bool noTotals = before.Where(s => s.GetProperty("stage").GetString() == "Scoreboard")
            .All(s => !s.GetProperty("data").TryGetProperty("teams", out JsonElement t) || t.ValueKind == JsonValueKind.Null);
        audit.Check(finale && quiet && noTotals, $"before the Finale no state names the saboteur and no Scoreboard shows team totals (finale: {finale}, quiet: {quiet}, no totals: {noTotals} over {before.Count(s => s.GetProperty("stage").GetString() == "Scoreboard")} scoreboards, {before.Count} states)");

        // The Finale unmasks them, on the TV and on their own phone (where the pill steps aside).
        JsonElement? finaleState = watch.History.Select(h => h.State).FirstOrDefault(s => s.GetProperty("stage").GetString() == "Finale") is { ValueKind: JsonValueKind.Object } f ? f : null;
        string sabId = (await Audit.SessionAsync(sab))!.YouId;
        bool unmasked = finaleState?.GetRawText() is { } raw && raw.Contains("\"saboteur\":true") && raw.Contains(sabId);
        await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Any(s => s.EndsWith("Finale")), 15000);
        await Task.Delay(2500);
        await tv.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", "tv-finale.png") });
        await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", "phone-finale.png") });
        string atFinale = await SecretShownAsync(sab);
        audit.Check(unmasked && atFinale == "", $"the Finale unmasks the saboteur, and their phone drops the pill there (unmasked: {unmasked}, phone shows: '{atFinale}')");

        await watch.DisposeAsync();
        foreach (var ctx in phones.Select(p => p.Context).Append(tv.Context)) await ctx.CloseAsync();
    }
}
