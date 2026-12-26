// UI audit driver for TuringTown: plays real game nights in real browsers (one TV page and three phone pages) and
// checks what a person would see. See README.md for the modes, prerequisites and what each check means.
using System.Diagnostics;
using Microsoft.Playwright;
using UiAudit;

var options = Options.Parse(args);
if (options is null)
{
    Console.WriteLine("""
        usage: dotnet run --project tools/UiAudit -- <mode> [options]
          modes:   capture     a night paused at every stage, screenshots at every viewport, coverage and reachability
                   plain       a night with no pauses: stage timings, console errors, one TV shot per stage
                   scenarios   screen lifecycle and reconnect scenarios
                   background  the TV in a headed browser, unfocused, in a background tab, minimised and hidden
                   sizes       Turing Town with 4 players and 1 bot, and with 2 players and 2 bots: screenshots and coverage
                   smoke       one short Turing Town game: every screen comes up, no console errors (CI runs this)
                   all         capture, sizes, plain and scenarios (background needs a desktop session, so run it on its own)
                   serve       only start the server with the audit settings, until Ctrl+C (to look around by hand)
          options: --url http://localhost:5299   a running server (for example one started with: serve)
                   --start-server                start (and stop) the built server with the audit settings
                   --configuration Debug         start the server's Debug build instead of its Release build
                   --out <dir>                   default tools/UiAudit/out/<mode>
                   --channel msedge|chrome       use an installed browser instead of Playwright's pinned Chromium
                   --only <words>                with scenarios: only the steps whose name contains these words
                   --before <dir>                with capture: side-by-side sheets against an earlier capture run
        """);
    return 2;
}

string repo = Options.FindRepoRoot();
Process? server = null;
int failures = 0;
try
{
    if (options.StartServer || options.Mode == "serve") server = await AuditServer.StartAsync(repo, options.Url, Path.Combine(repo, "tools", "UiAudit", "out", "server.log"),
        options.Configuration, options.Mode == "smoke" ? AuditServer.SmokeSettings : null);
    if (options.Mode == "serve")
    {
        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        Audit.Log($"serving {options.Url} with the audit settings; Ctrl+C stops it");
        await stop.Task;
        return 0;
    }

    using IPlaywright playwright = await Playwright.CreateAsync();
    foreach (string mode in options.Mode == "all" ? ["capture", "sizes", "plain", "scenarios"] : new[] { options.Mode })
    {
        string outDir = Path.GetFullPath(options.Out ?? Path.Combine(repo, "tools", "UiAudit", "out", mode));
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Directory.CreateDirectory(outDir);
        var audit = new Audit(playwright, options, outDir);
        Audit.Log($"== {mode} -> {outDir}");
        int failed = mode switch
        {
            "capture" => await new Night(audit, capture: true).RunAsync(),
            "plain" => await new Night(audit, capture: false).RunAsync(),
            "scenarios" => await new Scenarios(audit).RunAsync(),
            "sizes" => await new RoomSizes(audit).RunAsync(),
            "smoke" => await new Smoke(audit).RunAsync(),
            "background" => await new Background(audit).RunAsync(),
            _ => throw new ArgumentException($"unknown mode {mode}")
        };
        Audit.Log($"== {mode}: {(failed == 0 ? "PASS" : $"{failed} FAILED")}");
        failures += failed;
    }
}
finally
{
    if (server is { HasExited: false })
    {
        server.Kill(entireProcessTree: true);
        await server.WaitForExitAsync();
    }
}
return failures == 0 ? 0 : 1;
