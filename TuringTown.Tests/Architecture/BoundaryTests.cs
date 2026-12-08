using System.Runtime.CompilerServices;
using TuringTown.Tests.Baselines;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// Core code must not know a game, and a game must not know another game, so that a new game is its own server folder,
/// its own client folder and one registration line. What still breaks that today is listed in <c>boundaries.txt</c>,
/// each line tagged with the audit item that removes it. The list may only shrink: a new coupling fails, and a coupling
/// that is gone fails until its line is removed (<c>TURINGTOWN_UPDATE_BASELINES=1</c> removes gone lines, never adds).
/// </summary>
public sealed class BoundaryTests
{
    private const string ListName = "boundaries.txt";

    private sealed record Entry(string Tag, string Key, string Rule, string Subject, string? Object);

    private sealed record AllowList(IReadOnlyList<string> Lines, IReadOnlyDictionary<string, string> Legend, IReadOnlyList<Entry> Entries);

    [Fact]
    public void Core_and_games_know_each_other_only_where_the_allow_list_says()
    {
        AllowList list = Read();
        (IReadOnlyList<string> found, Boundaries scan) = Scan(list);

        string[] added = found.Except(list.Entries.Select(e => e.Key)).ToArray();
        Assert.True(added.Length == 0,
            "New couplings between core and a game, or between two games. Reach the game through a core contract instead " +
            $"(see TuringTown.Tests/Architecture/{ListName} for what each rule means):\n  " + string.Join("\n  ", added));

        Entry[] gone = list.Entries
            .Where(e => !found.Contains(e.Key) && !(e.Rule == "place" && scan.StillMisplaced(e.Subject, e.Object!)))
            .ToArray();
        if (gone.Length > 0 && Baseline.Updating)
        {
            Prune(list, gone);
            return;
        }
        Assert.True(gone.Length == 0,
            $"These allowed couplings are gone: remove their lines from {ListName} (or run the tests with " +
            $"{Baseline.UpdateVariable}=1), so the list keeps shrinking:\n  " + string.Join("\n  ", gone.Select(e => e.Key)));
    }

    [Fact]
    public void Every_allowed_coupling_names_the_audit_item_that_removes_it()
    {
        AllowList list = Read();

        string[] untagged = list.Entries.Where(e => !list.Legend.ContainsKey(e.Tag)).Select(e => $"{e.Tag} {e.Key}").ToArray();
        string[] unused = list.Legend.Keys.Where(tag => list.Entries.All(e => e.Tag != tag)).ToArray();
        string[] repeated = list.Entries.GroupBy(e => e.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();

        Assert.True(untagged.Length == 0, "Lines whose tag is not in the legend:\n  " + string.Join("\n  ", untagged));
        Assert.True(unused.Length == 0, "Legend items with no line left (remove them): " + string.Join(", ", unused));
        Assert.True(repeated.Length == 0, "Lines listed twice:\n  " + string.Join("\n  ", repeated));
        Assert.All(list.Entries.Where(e => e.Rule == "place"), e => Assert.NotNull(e.Object));
    }

    [Fact]
    public void The_scan_finds_each_kind_of_coupling_in_a_made_up_repository()
    {
        // Guards the scanner itself: if a rule silently stopped matching, the real allow-list would look clean.
        string root = Directory.CreateTempSubdirectory("boundaries").FullName;
        try
        {
            void Put(string path, string text)
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }

            Put("TuringTown.slnx", "");
            Put("TuringTown.Tests/Baselines/stages.txt", "# comment\nalpha-game Spin SpinData\ngame-night Finale FinaleData\n");
            Put("game/src/minigames/alpha-game/data/game.json", """{"id":"alpha-game"}""");
            Put("game/src/minigames/beta-game/data/game.json", """{"id":"beta-game"}""");
            Put("game/src/narration/manifest.json", """[{"key":"hello","category":"intro"},{"key":"bye","category":"goodbye"}]""");

            Put("Services/Games/AlphaGame/AlphaEngine.cs", "namespace X;\npublic sealed class AlphaEngine { BetaThing b; string p = \"alpha-task\"; string s = \"Spin\"; }\n");
            Put("Services/Games/AlphaGame/AlphaGameStages.cs", "namespace X;\npublic static class AlphaGameStages { public const string Spin = \"Spin\"; }\n");
            Put("Services/Games/AlphaGame/Prompts/alpha-task.md", "version: 1");
            Put("Services/Ai/Prompts/beta-task.md", "version: 1");
            Put("Services/Games/BetaGameEngine.cs", "namespace X;\npublic sealed class BetaThing { string p = \"beta-task\"; }\n");
            Put("Services/Games/Moved.cs", "namespace X;\npublic sealed class Declared { }\n");
            Put("Services/Core.cs", """
                namespace X;
                // AlphaEngine in a comment is not a reference, nor is "AlphaEngine" in a message.
                public sealed class Core
                {
                    object e = typeof(AlphaEngine);
                    Declared d;
                    string s = $"{(true ? "alpha-game" : "x")}";
                    int AlphaGameLimit;
                    string st = "Spin";
                }
                """);
            Put("Program.cs", "using X;\nservices.AddGames(c, g => g\n    .Add<AlphaGameModule, AlphaGameOptions>(AlphaGameOptions.SectionName));\npublic partial class Program { }\n");

            Put("game/src/core/a.js", """
                import {x} from '../minigames/alpha-game/index.js';
                // 'alpha-game' in a comment is not an id.
                const re = /'/g;
                if (state.stage === 'Spin') session.invoke('Buzz');
                const id = 'alpha-game';
                """);
            Put("game/src/minigames/alpha-game/music.js", "export const TRACKS = {\n    alpha_song: {file: 'a.mp3'},\n};\n");
            Put("game/src/minigames/beta-game/music.js", "import {y} from '../alpha-game/music.js';\nexport const t = () => `alpha_song`;\n");

            (IReadOnlyList<string> found, Boundaries scan) = Boundaries.Run(root, new() { ["Declared"] = "beta-game" });

            Assert.Equal(["alpha-game", "beta-game"], scan.Games);
            string[] expected =
            [
                "place Services/Games/BetaGameEngine.cs beta-game",
                "place Services/Ai/Prompts/beta-task.md beta-game",
                "cross AlphaEngine BetaThing",
                "ref Core AlphaEngine",
                "ref Core Declared",
                "id Core alpha-game",
                "name Core AlphaGameLimit",
                "stage Core Spin",
                "literal AlphaEngine Spin",
                "import core/a.js minigames/alpha-game/index.js",
                "stage core/a.js Spin",
                "invoke core/a.js Buzz",
                "id core/a.js alpha-game",
                "cross minigames/beta-game/music.js minigames/alpha-game/music.js",
                "borrow minigames/beta-game/music.js alpha_song",
                "narration hello"
            ];
            Assert.Empty(expected.Except(found));
            Assert.True(scan.StillMisplaced("Declared", "beta-game"));
            // Comments, the registration line and a prompt in its own game's folder are not couplings.
            Assert.DoesNotContain(found, f => f.StartsWith("ref Program") || f.StartsWith("name Program") || f.Contains("alpha-task")
                || f.Contains("narration bye") || f.Contains("AlphaGameStages"));
            Assert.Single(found, f => f == "id core/a.js alpha-game");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_games_are_read_from_their_game_json()
    {
        (_, Boundaries scan) = Scan(Read());

        // Other games may have a folder too (a new game adds its own), so only the built-in ones are named here.
        Assert.Subset(scan.Games.ToHashSet(), new HashSet<string> { "shout-out", "turing-town", "witty-bits" });
        Assert.Equal(scan.Games.Order(StringComparer.Ordinal), scan.Games);
        Assert.Equal("ShoutOut", Boundaries.Pascal("shout-out"));
    }

    private static (IReadOnlyList<string>, Boundaries) Scan(AllowList list) =>
        Boundaries.Run(RepoRoot(), list.Entries.Where(e => e.Rule == "place").ToDictionary(e => e.Subject, e => e.Object!));

    private static AllowList Read()
    {
        string[] lines = File.ReadAllLines(ListPath());
        Dictionary<string, string> legend = [];
        List<Entry> entries = [];
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('@'))
            {
                int space = line.IndexOf(' ');
                legend[line[1..space]] = line[(space + 1)..];
                continue;
            }
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(parts.Length is 3 or 4, $"{ListName}: a line is \"<tag> <rule> <subject> [<object>]\", not \"{line}\".");
            entries.Add(new Entry(parts[0], string.Join(' ', parts[1..]), parts[1], parts[2], parts.Length == 4 ? parts[3] : null));
        }
        return new AllowList(lines, legend, entries);
    }

    /// <summary>Removes the lines of couplings that are gone, and legend items with no line left.</summary>
    private static void Prune(AllowList list, IReadOnlyCollection<Entry> gone)
    {
        HashSet<string> goneKeys = gone.Select(e => e.Key).ToHashSet();
        HashSet<string> usedTags = list.Entries.Where(e => !goneKeys.Contains(e.Key)).Select(e => e.Tag).ToHashSet();
        IEnumerable<string> kept = list.Lines.Where(raw =>
        {
            string line = raw.Trim();
            if (line.StartsWith('@')) return usedTags.Contains(line[1..line.IndexOf(' ')]);
            if (line.Length == 0 || line.StartsWith('#')) return true;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return !goneKeys.Contains(string.Join(' ', parts[1..]));
        });
        File.WriteAllText(ListPath(), string.Join('\n', kept) + "\n");
    }

    private static string ListPath([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, ListName);

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TuringTown.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
