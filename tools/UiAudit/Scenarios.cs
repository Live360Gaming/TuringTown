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
        await Step("a phone and the TV miss a whole round between two Lineups", MissedRoundAsync);
        await Step("the same stage twice in a row: Planning, and Witty Bits' results", RepeatedStagesAsync);
        await Step("the saboteur: one phone told, kept through a refresh, hidden totals, unmasked at the Finale", SaboteurAsync);
        Audit.Log("not tested here: a server restart ends every room (they live in memory), so phones are told the game has ended");
        Audit.Log("not tested here: a room nobody is connected to closes after Game:AbandonedRoomMinutes (10); RoomSweeperTests covers it on a fake clock");
        return audit.Finish();
    }

    private async Task Step(string name, Func<Task> run)
    {
        if (audit.Options.Only is { } only && !name.Contains(only, StringComparison.OrdinalIgnoreCase)) return;
        Audit.Log($"-- {name}");
        try { await run(); }
        catch (Exception ex)
        {
            audit.Check(false, $"{name}: {ex.Message.Split('\n')[0]}");
            File.AppendAllText(Path.Combine(audit.Out, "exceptions.txt"), $"{name}\n{ex}\n\n");
        }
    }

    // ---------------------------------------------------------------- helpers

    private Task<(IPage Tv, string Code, HostWatch Watch, RoomApi Api)> NewRoomAsync() => Rooms.HostAsync(audit, _browser);

    private Task<IPage> NewPlayerAsync(string who, string code, IBrowserContext? context = null) => Rooms.PlayerAsync(audit, _browser, who, code, context);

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
        await Audit.WaitAsync(async () => (await Audit.ScenesAsync(p0Tab2)).Length > 0 && !(await Audit.ScenesAsync(p0Tab2)).Contains("Preloader"), Rooms.MenuTimeoutMs);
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
        bool otherJoined = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0Other))?.Joined == true, Rooms.MenuTimeoutMs);
        bool firstStopped = await Audit.WaitForSceneAsync(p0, "MainMenu", 10000);
        string takenNotice = firstStopped ? await MenuNoticeAsync(p0) : "";
        await Task.Delay(10000);
        bool noLoop = await OnMenuAsync(p0) && (await Audit.SessionAsync(p0Other))?.Joined == true;
        audit.Check(otherJoined && firstStopped && takenNotice.Contains("another screen") && noLoop && watch.RosterCount == seats && watch.HasSeat(p0Key),
            $"another device takes the seat: the first stops with a note and does not take it back (joined: {otherJoined}, no loop: {noLoop}, note: \"{takenNotice}\", seats {watch.RosterCount})");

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
        bool writing = await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() == "Writing"), 90000);
        if (!writing) throw new Exception("the game never reached Writing");
        long writingSeq = watch.StageSeq;
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0))?.StageSeq == writingSeq, 10000);
        string p0Id = (await Audit.SessionAsync(p0))!.YouId;

        // Off the network in the middle of writing: the send fails at once; back online it sends once.
        await Audit.DropAsync(p0);
        await Task.Delay(800);
        object answer = new { text = "tacos" };
        string refusal = "";
        try { await Audit.ActAsync(p0, "answer", answer); }
        catch (PlaywrightException ex) { refusal = ex.Message; }
        audit.Check(refusal.Contains("Reconnecting"), "a submission while offline is refused at once, not queued");
        await Audit.OnlineAsync(p0);
        bool back = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0)) is { Joined: true } v && v.StageSeq == writingSeq, 20000);
        await Audit.ActAsync(p0, "answer", answer);
        // The reply to a submission can be lost; sending it again (here on purpose) must not count twice.
        await Audit.ActAsync(p0, "answer", answer);
        // The bots write once half of the humans have; then nothing but the idle phone is missing.
        await Audit.WaitAsync(() => Task.FromResult(watch.Progress.ValueKind == JsonValueKind.Object
            && watch.Progress.GetProperty("done").GetInt32() >= watch.Progress.GetProperty("total").GetInt32() - 1), 10000);
        await Task.Delay(500);
        int done = watch.Progress.ValueKind == JsonValueKind.Object ? watch.Progress.GetProperty("done").GetInt32() : -1;
        int total = watch.Progress.ValueKind == JsonValueKind.Object ? watch.Progress.GetProperty("total").GetInt32() : -1;
        int bots = total - 2;
        audit.Check(back && done == bots + 1, $"back online: same stage, and an answer sent twice counts once (done {done} of {total}, {bots} bots)");

        // Dropping again after sending: the rejoined phone shows it already answered (from the server, not memory).
        await Audit.DropAsync(p0);
        await Task.Delay(1000);
        await Audit.OnlineAsync(p0);
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p0))?.Joined == true, 20000);
        // Held on this stage while the page reloads (joining works while paused).
        if (watch.StageSeq != writingSeq) throw new Exception("Writing ended before the refresh check");
        await watch.InvokeAsync("SetPaused", true);
        try
        {
            await p0.ReloadAsync();
            bool waiting = await Audit.WaitAsync(() => p0.EvaluateAsync<bool>(
                "() => { const s = window.__ttAudit?.game.scene.getScene('TuringTownPlayerWriting'); return !!s?.sys.isActive() && s.submitted === true && !s.form; }"), 30000);
            audit.Check(waiting && watch.StageSeq == writingSeq, "a refreshed phone that already sent its answer is shown as waiting, not the form again");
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
        // `&pause`: from here this TV and a phone show the pause, which the audit's pages otherwise ignore (core/pause.js).
        await tv.GotoAsync($"{audit.Url}/?audit&pause");
        bool tvBack = await Audit.WaitAsync(async () => (await Audit.SessionAsync(tv)) is { Joined: true } && (await Audit.ScenesAsync(tv)).Any(s => s.StartsWith("TuringTownHost") || s.StartsWith("GameNightHost")), 40000);
        string tvRoom = await tv.EvaluateAsync<string>("() => window.__ttAudit?.game.registry.get('session')?.roomCode ?? ''");
        audit.Check(tvBack && tvRoom == code, $"a refreshed TV goes back into its room on the game's screen (back: {tvBack}, same room: {tvRoom == code})");

        // ESC on the TV pauses the game on every screen; quitting asks first, and Resume goes on.
        await p1.GotoAsync($"{audit.Url}/?audit&pause");
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(p1)) is { Joined: true }, 20000);
        long seqBeforeEsc = watch.StageSeq;
        string tvScreen = (await Audit.ScenesAsync(tv)).First(s => s.StartsWith("TuringTownHost") || s.StartsWith("GameNightHost"));
        await tv.Keyboard.PressAsync("Escape");
        Task<bool> PhoneCovered(bool on) => Audit.WaitAsync(async () => await p1.Locator(".tt-pause-cover").CountAsync() == (on ? 1 : 0), 5000);
        bool pausedAll = await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Contains("Paused"), 5000) && await PhoneCovered(true) && watch.Paused;
        await Night.Tap(tv, "Paused", "quitBtn", touch: false);
        bool asked = await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Contains("QuitConfirm"), 5000);
        await Night.Tap(tv, "QuitConfirm", "cancelBtn", touch: false);
        bool closedDialog = await Audit.WaitAsync(async () => !(await Audit.ScenesAsync(tv)).Contains("QuitConfirm"), 5000);
        await Night.Tap(tv, "Paused", "resumeBtn", touch: false);
        bool resumed = await PhoneCovered(false) && !watch.Paused && !(await Audit.ScenesAsync(tv)).Contains("Paused");
        audit.Check(pausedAll && resumed, $"ESC on the TV pauses the TV and the phones, and Resume goes on (paused: {pausedAll}, resumed: {resumed})");
        bool stillOn = (await Audit.SessionAsync(tv)) is { Joined: true, Closed: false } && watch.StageSeq >= seqBeforeEsc;
        audit.Check(asked && closedDialog && stillOn, $"Quit on the pause screen asks first, and Cancel keeps the game going (asked: {asked}, cancelled: {closedDialog}, still on: {stillOn}, on {tvScreen})");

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
            await Audit.WaitAsync(async () => (await Audit.ScenesAsync(tv)).Contains("Paused"), 5000);
            await Night.Tap(tv, "Paused", "quitBtn", touch: false);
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

    /// <summary>
    /// A phone and the TV drop in one Lineup and come back in the next. The scene has the same name both times, so only what
    /// is on the screen tells whether it is this round's: its prompt, no pick left over, and the chat that has opened.
    /// </summary>
    private async Task MissedRoundAsync()
    {
        var (tv, code, watch, api) = await NewRoomAsync();
        IPage p0 = await NewPlayerAsync("m0", code);
        IPage p1 = await NewPlayerAsync("m1", code);
        await api.PutSettingsAsync(new { games = new[] { "turing-town" }, finalReveal = true });
        await Rooms.StartAsync(watch, p0, p1);

        await Rooms.WaitForStageAsync(watch, "Writing", 1, 120000);
        await AnswerAsync(watch, p0, "waffles at midnight");
        await AnswerAsync(watch, p1, "a nap in the sun");
        JsonElement first = await Rooms.WaitForStageAsync(watch, "Lineup", 1, 45000);
        await OnStageAsync(watch, tv, p0, p1);
        if (!await Screen.TapCardAsync(p1)) throw new Exception("no card to tap in round 1's Lineup");
        // The same probes must see a pick here, or "no pick" below would prove nothing.
        bool pickSeen = await Audit.WaitAsync(async () => (await Screen.LineupAsync(p1)).PickShown, 5000);
        bool firstPrompt = await Screen.ShowsAsync(p1, "TuringTownPlayerLineup", Prompt(first)) && await Screen.ShowsAsync(tv, "TuringTownHostLineup", Prompt(first));
        audit.Check(pickSeen && firstPrompt, $"round 1's Lineup shows its prompt on both screens and the phone's pick (pick: {pickSeen}, prompt: {firstPrompt})");

        await Audit.DropAsync(p1);
        await Audit.DropAsync(tv);
        // Only the phone still here is waited for; if it does not lock in, the Lineup just runs its full time.
        if (await Screen.TapCardAsync(p0)) await Screen.LockInAsync(p0);
        await Rooms.WaitForStageAsync(watch, "Writing", 2, 60000);
        await AnswerAsync(watch, p0, "cold pizza");
        JsonElement second = await Rooms.WaitForStageAsync(watch, "Lineup", 2, 45000);
        long seq = watch.StageSeq;
        await OnStageAsync(watch, p0);
        await Audit.ActAsync(p0, "chat.send", new { text = "anyone back yet" });

        // Held here while they reconnect (joining works while paused).
        await watch.InvokeAsync("SetPaused", true);
        try
        {
            await Audit.OnlineAsync(p1);
            await Audit.OnlineAsync(tv);
            bool back = await Audit.WaitAsync(async () => (await Audit.SessionAsync(p1)) is { Joined: true } a && a.StageSeq == seq
                && (await Audit.SessionAsync(tv)) is { Joined: true } b && b.StageSeq == seq, 30000);
            await Task.Delay(1500);
            string shots = Path.Combine(audit.Out, "missed-round");
            Directory.CreateDirectory(shots);
            await p1.ScreenshotAsync(new() { Path = Path.Combine(shots, "phone.png") });
            await tv.ScreenshotAsync(new() { Path = Path.Combine(shots, "tv.png") });

            LineupView phone = await Screen.LineupAsync(p1);
            bool phonePrompt = await OnlyShowsAsync(p1, "TuringTownPlayerLineup", Prompt(second), Prompt(first));
            bool tvPrompt = await OnlyShowsAsync(tv, "TuringTownHostLineup", Prompt(second), Prompt(first));
            audit.Check(back && phonePrompt && !phone.PickShown && phone.ChatReachable && watch.StageSeq == seq,
                $"a phone away from one Lineup to the next shows the new round (back: {back}, new prompt only: {phonePrompt}, a pick it never made: {phone.PickShown}, chat box on screen: {phone.ChatReachable})");
            audit.Check(back && tvPrompt, $"a TV away from one Lineup to the next shows the new round (back: {back}, new prompt only: {tvPrompt})");
        }
        finally { await watch.InvokeAsync("SetPaused", false); }

        await watch.InvokeAsync("CloseRoom");
        await watch.DisposeAsync();
        foreach (var ctx in new[] { tv.Context, p0.Context, p1.Context }) await ctx.CloseAsync();
    }

    /// <summary>
    /// Stages the server enters twice in a row, with nobody dropping: Planning (choosing, then the chosen games) and Witty
    /// Bits' MatchupResult (a prompt only one of its two players answered is not voted on). Each entry must be on the screen.
    /// </summary>
    private async Task RepeatedStagesAsync()
    {
        // The host picks no games, so the night has its Planning.
        var (tv, code, watch, _) = await NewRoomAsync();
        IPage p0 = await NewPlayerAsync("n0", code);
        IPage p1 = await NewPlayerAsync("n1", code);
        await Rooms.StartAsync(watch, p0, p1);
        bool chosen = await Audit.WaitAsync(() => Task.FromResult(watch.Latest.GetProperty("stage").GetString() == "Planning" && Order(watch.Latest).Length > 0), 30000);
        if (!chosen) throw new Exception($"the night never showed its plan (it is in {HostWatch.Key(watch.Latest)})");
        string[] order = Order(watch.Latest);
        int entries = watch.History.Select(h => h.State).Where(s => s.GetProperty("stage").GetString() == "Planning").Select(s => s.GetProperty("stageSeq").GetInt64()).Distinct().Count();
        await OnStageAsync(watch, tv, p0, p1);
        await Task.Delay(1500);
        string shots = Path.Combine(audit.Out, "repeated-stages");
        Directory.CreateDirectory(shots);
        await tv.ScreenshotAsync(new() { Path = Path.Combine(shots, "planning-tv.png") });
        await p0.ScreenshotAsync(new() { Path = Path.Combine(shots, "planning-phone.png") });
        var plan = new List<string>();
        foreach ((string who, IPage page, string scene) in new[] { ("tv", tv, "GameNightHostPlanning"), ("n0", p0, "GameNightPlayerPlanning"), ("n1", p1, "GameNightPlayerPlanning") })
        {
            string[] texts = await Screen.TextsAsync(page, scene);
            if (!order.All(title => texts.Any(t => t.Contains(title))) || texts.Any(t => t.Contains("is choosing"))) plan.Add($"{who} shows: {string.Join(" / ", texts)}");
        }
        audit.Check(entries == 2 && plan.Count == 0, $"Planning, entered {entries} times, ends on the chosen games on the TV and both phones ({(plan.Count == 0 ? string.Join(", ", order) : string.Join("; ", plan))})");
        await CloseAsync(watch, tv, p0, p1);

        // Two idle phones: only the bots answer, so their prompts shared with a human go straight to the result.
        (tv, code, watch, RoomApi api) = await NewRoomAsync();
        p0 = await NewPlayerAsync("w0", code);
        p1 = await NewPlayerAsync("w1", code);
        await api.PutSettingsAsync(new { games = new[] { "witty-bits" }, finalReveal = false, saboteur = "Off" });
        await Rooms.StartAsync(watch, p0, p1);
        var wrong = new List<string>();
        int results = 0, repeats = 0;
        string lastStage = "", lastPrompt = "";
        DateTime until = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < until)
        {
            if (!watch.States.TryTake(out JsonElement state, TimeSpan.FromSeconds(1))) continue;
            string stage = state.GetProperty("stage").GetString()!;
            if (stage == "Results") break;
            if (stage == "MatchupResult")
            {
                results++;
                bool repeat = lastStage == stage;
                if (repeat) repeats++;
                await OnStageAsync(watch, tv, p0, p1);
                string prompt = Prompt(state), key = $"{HostWatch.Key(state)} #{results}";
                if (!await Screen.ShowsAsync(tv, "WittyBitsHostMatchupResult", prompt)) wrong.Add($"{key}: the TV does not show \"{prompt}\"");
                if (repeat && await Screen.ShowsAsync(tv, "WittyBitsHostMatchupResult", lastPrompt)) wrong.Add($"{key}: the TV still shows \"{lastPrompt}\"");
                foreach (IPage page in new[] { p0, p1 })
                {
                    string me = (await Audit.SessionAsync(page))!.YouId;
                    bool mine = state.GetProperty("data").GetProperty("answers").EnumerateArray().Any(a => a.GetProperty("authorId").GetString() == me);
                    string words = mine ? "You did not answer this one." : "Look at the TV";
                    if (!await Screen.ShowsAsync(page, "WittyBitsPlayerMatchupResult", words)) wrong.Add($"{key}: a phone does not show \"{words}\"");
                }
                if (repeat) await tv.ScreenshotAsync(new() { Path = Path.Combine(shots, $"matchup-result-{results}-tv.png") });
                lastPrompt = prompt;
            }
            lastStage = stage;
        }
        audit.Check(repeats > 0 && wrong.Count == 0, $"every Witty Bits result is on the screens, also right after another ({results} results, {repeats} right after another{(wrong.Count == 0 ? "" : "; " + string.Join("; ", wrong))})");
        await CloseAsync(watch, tv, p0, p1);

        static string[] Order(JsonElement state) => state.GetProperty("data").GetProperty("order").EnumerateArray().Select(g => g.GetProperty("title").GetString()!).ToArray();
        static async Task CloseAsync(HostWatch watch, params IPage[] pages)
        {
            await watch.InvokeAsync("CloseRoom");
            await watch.DisposeAsync();
            foreach (IPage page in pages) await page.Context.CloseAsync();
        }
    }

    private static string Prompt(JsonElement state) => state.GetProperty("data").GetProperty("prompt").GetString()!;

    private static async Task<bool> OnlyShowsAsync(IPage page, string scene, string words, string not) =>
        await Screen.ShowsAsync(page, scene, words) && !await Screen.ShowsAsync(page, scene, not);

    /// <summary>Waits until every page is in the server's current stage, and has had a moment to draw it.</summary>
    private static async Task OnStageAsync(HostWatch watch, params IPage[] pages)
    {
        foreach (IPage page in pages)
            await Audit.WaitAsync(async () => (await Audit.SessionAsync(page))?.StageSeq == watch.StageSeq, 10000);
        await Task.Delay(1000);
    }

    private static async Task AnswerAsync(HostWatch watch, IPage page, string text)
    {
        await Audit.WaitAsync(async () => (await Audit.SessionAsync(page))?.StageSeq == watch.StageSeq, 10000);
        await Audit.ActAsync(page, "answer", new { text });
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

    /// <summary>
    /// A phone refreshed in a stage with a form gets its secret card again: the card is really on top (what a finger would
    /// touch at its title, its centre and all over it), and the form is back once it is dismissed.
    /// </summary>
    private async Task SecretOverFormAsync(IPage sab, HostWatch watch, string stage, int round, string form)
    {
        await Rooms.WaitForStageAsync(watch, stage, round, 120000);
        long seq = watch.StageSeq;
        await watch.InvokeAsync("SetPaused", true);
        try
        {
            await sab.ReloadAsync();
            bool back = await Audit.WaitAsync(async () => (await Audit.SessionAsync(sab)) is { Joined: true } v && v.StageSeq == seq
                && (await Audit.ScenesAsync(sab)).Contains($"TuringTownPlayer{stage}"), 40000);
            bool card = back && await Audit.WaitAsync(async () => await SecretShownAsync(sab) == "card", 10000);
            await Task.Delay(500);
            string covered = card ? await Screen.OverSecretCardAsync(sab) : "no card";
            await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", $"{stage.ToLowerInvariant()}-card.png") });
            bool dismissed = card && await DismissSecretAsync(sab) && await Audit.WaitAsync(async () => await SecretShownAsync(sab) == "pill", 5000);
            bool usable = dismissed && await Audit.WaitAsync(() => Screen.ReachableAsync(sab, form), 5000);
            await sab.ScreenshotAsync(new() { Path = Path.Combine(audit.Out, "saboteur", $"{stage.ToLowerInvariant()}-form.png") });
            audit.Check(covered == "" && usable, $"the secret card is on top of the form in {stage}, and the form is back after it (over the card: {(covered == "" ? "nothing" : covered)}, dismissed: {dismissed}, form usable: {usable})");
        }
        finally { await watch.InvokeAsync("SetPaused", false); }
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

        // The card over a screen with an HTML form: a form always draws over the canvas, so it has to step aside.
        await SecretOverFormAsync(sab, watch, "Writing", 1, "textarea");
        await Rooms.WaitForStageAsync(watch, "Writing", 2, 90000);
        for (int i = 0; i < phones.Count; i++) await AnswerAsync(watch, phones[i], $"answer number {i + 1}");
        await SecretOverFormAsync(sab, watch, "Lineup", 2, Screen.ChatInput);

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
