using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Speech;

/// <summary>
/// Runs the Kokoro speech service (<c>tools/Narration</c>, a Node process) beside the app, so that one image can speak with
/// nothing else to set up. It does nothing unless <see cref="SpeechOptions.StartService"/> is on. The game never depends on
/// it: while it is starting, down or slow, <see cref="KokoroSpeech"/> gives no clip and the words are only shown. A service
/// that stops is started again, less and less often if it keeps stopping.
/// </summary>
public sealed class SpeechServiceHost(IOptions<SpeechOptions> options, TimeProvider time, ILogger<SpeechServiceHost> logger) : BackgroundService
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    // A service that ran this long was fine: the next stop is a new problem, not the same one again.
    private static readonly TimeSpan Settled = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SpeechOptions o = options.Value;
        if (o.Provider != SpeechProvider.Kokoro || !o.StartService) return;

        TimeSpan wait = FirstWait;
        while (!stoppingToken.IsCancellationRequested)
        {
            long started = time.GetTimestamp();
            string ended;
            try
            {
                ended = $"stopped with code {await RunAsync(StartInfo(o), stoppingToken)}";
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                ended = $"could not run: {ex.Message}";
            }

            if (time.GetElapsedTime(started) >= Settled) wait = FirstWait;
            logger.LogWarning("The speech service {Ended}. Lines are only shown until it is back; trying again in {Wait}s", ended, wait.TotalSeconds);
            try
            {
                await Task.Delay(wait, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            wait = wait * 2 < LongestWait ? wait * 2 : LongestWait;
        }
    }

    internal static ProcessStartInfo StartInfo(SpeechOptions o)
    {
        Uri endpoint = new(o.Endpoint);
        ProcessStartInfo info = new("node") { WorkingDirectory = o.ServiceDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("src/serve.js");
        // Only what it needs: the app's own settings (keys, connection strings) are none of its business.
        string? path = Environment.GetEnvironmentVariable("PATH"), home = Environment.GetEnvironmentVariable("HOME"), temp = Environment.GetEnvironmentVariable("TMPDIR"),
            ffmpeg = Environment.GetEnvironmentVariable("FFMPEG_BIN");
        info.Environment.Clear();
        foreach ((string name, string? value) in new[] { ("PATH", path), ("HOME", home), ("TMPDIR", temp), ("FFMPEG_BIN", ffmpeg) })
            if (!string.IsNullOrEmpty(value)) info.Environment[name] = value;
        info.Environment["HOST"] = endpoint.Host;
        info.Environment["PORT"] = endpoint.Port.ToString();
        info.Environment["NODE_ENV"] = "production";
        return info;
    }

    private async Task<int> RunAsync(ProcessStartInfo info, CancellationToken ct)
    {
        using Process process = new() { StartInfo = info };
        // The service prints the words it reads, which can be a player's, so only its errors reach the app's log.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) logger.LogWarning("Speech service: {Line}", e.Data);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            // The game comes first when they compete for a small server's processor.
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // It runs at normal priority, or it has stopped already.
        }
        logger.LogInformation("The speech service was started (process {Id})", process.Id);

        try
        {
            await process.WaitForExitAsync(ct);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // It stopped by itself.
            }
            throw;
        }
    }
}
