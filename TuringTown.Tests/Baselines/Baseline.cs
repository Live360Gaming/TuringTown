using System.Runtime.CompilerServices;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// Golden files that pin what the server promises to clients and to deployments (the wire, the hub, the settings keys).
/// A change to one is a change to a contract, so it must show up in review: the test fails until the golden file is
/// regenerated on purpose with <c>TURINGTOWN_UPDATE_BASELINES=1</c> and the diff of the file is read.
/// </summary>
internal static class Baseline
{
    public const string UpdateVariable = "TURINGTOWN_UPDATE_BASELINES";

    public static bool Updating => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>The golden file as checked in (copied next to the test assembly), or null when there is none yet.</summary>
    public static string? Read(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Baselines", name);
        return File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
    }

    /// <summary>Writes the golden file into the source tree (only when <see cref="Updating"/>).</summary>
    public static void Write(string name, string content, [CallerFilePath] string here = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(here)!, name);
        File.WriteAllText(path, content.ReplaceLineEndings("\n"));
    }

    /// <summary>Fails unless <paramref name="actual"/> is exactly the golden file <paramref name="name"/>.</summary>
    public static void Match(string name, string actual)
    {
        actual = actual.ReplaceLineEndings("\n");
        if (Updating)
        {
            Write(name, actual);
            return;
        }

        string? expected = Read(name);
        Assert.True(expected is not null, $"There is no golden file Baselines/{name}. Run the tests with {UpdateVariable}=1 to write it, then review it.");
        Assert.True(expected == actual, $"Baselines/{name} no longer matches. If the change is intended, run the tests with {UpdateVariable}=1 and review the diff of the file.\n{FirstDifference(expected!, actual)}");
    }

    private static string FirstDifference(string expected, string actual)
    {
        string[] e = expected.Split('\n'), a = actual.Split('\n');
        for (int i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            string? le = i < e.Length ? e[i] : null, la = i < a.Length ? a[i] : null;
            if (le != la) return $"First difference at line {i + 1}:\n  golden: {le ?? "(end of file)"}\n  now:    {la ?? "(end of file)"}";
        }
        return "";
    }
}
