using System.Runtime.CompilerServices;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// Core code must not know a game, and a game must not know another game, so that a new game is its own server folder,
/// its own client folder and one registration line. The scan (<see cref="Boundaries"/>) reports each coupling as
/// "<c>rule subject [object]</c>":
/// <list type="bullet">
/// <item><c>place &lt;file or type&gt; &lt;game&gt;</c>: belongs to the game but is not in its folder (Services/Games/&lt;Game&gt;/).</item>
/// <item><c>ref &lt;core type&gt; &lt;type&gt;</c>: core code names a game's type.</item>
/// <item><c>cross &lt;type|file&gt; &lt;other&gt;</c>: a game names another game's type, or imports another game's file.</item>
/// <item><c>stage &lt;core&gt; &lt;stage&gt;</c>: core names a game's stage.</item>
/// <item><c>name &lt;core type&gt; &lt;name&gt;</c>: a core identifier carries a game's name.</item>
/// <item><c>id &lt;core&gt; &lt;game id&gt;</c>: core spells a game's id.</item>
/// <item><c>action &lt;core&gt; &lt;action&gt;</c>: core spells a game's own action (only the shared chat actions are core's).</item>
/// <item><c>member &lt;Type.Member&gt;</c>: a core contract has a member only some games need.</item>
/// <item><c>import &lt;core file&gt; &lt;file&gt;</c>: client core imports a game's file.</item>
/// <item><c>borrow &lt;file&gt; &lt;key&gt;</c>: a file uses an asset key another game declares.</item>
/// <item><c>invoke &lt;file&gt; &lt;hub method&gt;</c>: the client calls a hub method that is not a night command (game actions go through Act).</item>
/// <item><c>narration &lt;key&gt;</c>: a game's narration line is in the shared manifest.</item>
/// </list>
/// Server subjects are top-level type names (Program is Program.cs's top-level code); client subjects are paths under
/// game/src. There are none today, and there must stay none.
/// </summary>
public sealed class BoundaryTests
{
    [Fact]
    public void Core_and_games_do_not_know_each_other()
    {
        (IReadOnlyList<string> found, _) = Boundaries.Run(RepoRoot(), []);

        Assert.True(found.Count == 0,
            "Couplings between core and a game, or between two games. Reach the game through a core contract instead " +
            "(the rules are explained on BoundaryTests):\n  " + string.Join("\n  ", found));
    }

    [Fact]
    public void The_scan_finds_each_kind_of_coupling_in_a_made_up_repository()
    {
        // Guards the scanner itself: if a rule silently stopped matching, the real scan would look clean.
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
            Put("Services/Games/AlphaGame/AlphaGameActions.cs",
                "namespace X;\npublic static class AlphaGameActions { const string Spin = \"spin-wheel\"; string n = \"Too late.\"; string c = \"chat.send\"; }\n");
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
                    string act = "spin-wheel", chat = "chat.send", note = "Too late.";
                }
                """);
            Put("Program.cs", "using X;\nservices.AddGames(c, g => g\n    .Add<AlphaGameModule, AlphaGameOptions>(AlphaGameOptions.SectionName));\npublic partial class Program { }\n");

            Put("game/src/core/a.js", """
                import {x} from '../minigames/alpha-game/index.js';
                // 'alpha-game' in a comment is not an id.
                const re = /'/g;
                if (state.stage === 'Spin') session.invoke('Buzz');
                const id = 'alpha-game';
                session.act('spin-wheel', {}); session.act('chat.send', {});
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
                "action Core spin-wheel",
                "action core/a.js spin-wheel",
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
                || f.Contains("narration bye") || f.Contains("AlphaGameStages") || f.Contains("chat.send") || f.Contains("Too late."));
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
        (_, Boundaries scan) = Boundaries.Run(RepoRoot(), []);

        // Other games may have a folder too (a new game adds its own), so only the built-in ones are named here.
        Assert.Subset(scan.Games.ToHashSet(), new HashSet<string> { "shout-out", "turing-town", "witty-bits" });
        Assert.Equal(scan.Games.Order(StringComparer.Ordinal), scan.Games);
        Assert.Equal("ShoutOut", Boundaries.Pascal("shout-out"));
    }

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TuringTown.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
