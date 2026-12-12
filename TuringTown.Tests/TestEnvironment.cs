using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TuringTown.Tests;

/// <summary>
/// Makes the tests behave the same on every machine. A developer's user secrets and environment may switch the real AI on
/// (<c>Ai:Provider=Foundry</c>), the archive or Azure content safety; a test run must never call Azure or depend on that. These
/// environment variables outrank user secrets, and a test that wants a setting overrides it in code (in-memory settings are
/// added last), so the evaluation tests, which build their own clients, are not affected either.
/// </summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable("Ai__Provider", "Scripted");
        Environment.SetEnvironmentVariable("Storage__ArchiveTranscripts", "false");
        Environment.SetEnvironmentVariable("ContentSafety__Provider", "None");
        Environment.SetEnvironmentVariable("Speech__Provider", "None");

        // The fake-clock loops (Harness.UntilAsync and friends) let the engines run with a Task.Delay(1) per step. Windows
        // rounds that up to its 15.6 ms timer tick, which made a simulated night take seconds of real time; a 1 ms tick
        // for the test run makes it about 1 ms. Linux already has fine timers. Released when the test process exits.
        if (OperatingSystem.IsWindows()) _ = timeBeginPeriod(1);
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint milliseconds);
}
