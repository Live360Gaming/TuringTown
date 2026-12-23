using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using TuringTown.Hubs;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// Finds every place where core code knows a game, or one game knows another, in the server and in the client. Each
/// finding is one line, <c>rule subject [object]</c>; <see cref="BoundaryTests"/> requires there to be none.
///
/// Who owns what:
/// <list type="bullet">
/// <item>Server: a top-level type belongs to a game when its file is in <c>Services/Games/&lt;Game&gt;/</c>, when its file
/// name starts with the game's name (<c>ShoutOutEngine.cs</c>), or when <c>declaredPlaces</c> says so
/// (a type that has not moved into its game's folder yet). A prompt belongs to the one game whose code uses it.
/// Everything else is core.</item>
/// <item>Client: a file belongs to a game when it is in <c>game/src/minigames/&lt;id&gt;/</c> for a game with a
/// <c>data/game.json</c>. Everything else is core, including <c>minigames/game-night</c> (the night's own screens).</item>
/// </list>
/// </summary>
internal sealed partial class Boundaries
{
    /// <summary>The hub methods every game shares: lobby and night commands, joining and leaving.</summary>
    public static readonly string[] CoreHubMethods =
    [
        "JoinAsHost", "JoinAsPlayer", "LeaveRoom", "CloseRoom", "OnDisconnectedAsync", "SetReady", "ChangeCharacter",
        "StartGame", "ContinueNight", "SetPaused", "TutorialStep", "TutorialDone", "Act"
    ];

    /// <summary>Stages core may name: the night's own and the shared tutorial's.</summary>
    public static readonly string[] CoreStages = ["Lobby", "Planning", "Scoreboard", "Highlights", "Finale", "Tutorial"];

    /// <summary>
    /// The actions every game with a chat shares (<c>ChatActions</c>). A game's own actions are the lowercase literals of
    /// its <c>&lt;Game&gt;Actions</c> class, and core never spells one.
    /// </summary>
    public static readonly string[] CoreActions = ["chat.send", "chat.typing"];

    /// <summary>String literals that spell a stage's name but mean something else (type, literal).</summary>
    public static readonly (string Type, string Literal)[] NotStages =
    [
        ("FoundryBotAgent", "Onboarding"), // the AI call kind Ai:Calls:Onboarding
        ("TuringTownAiCalls", "Onboarding") // where that call kind is declared
    ];

    /// <summary>
    /// The narration categories the night itself owns: the Finale's goodbye, and the town cast's gags in the lobby, as
    /// the night starts, on the Scoreboard and at the Highlights. Every other line belongs to a game.
    /// </summary>
    public static readonly string[] CoreNarrationCategories = ["goodbye", "lobby_join", "lobby_wait", "lobby_ready", "night_start", "scoreboard", "highlights"];

    /// <summary>The members core contracts may have that are about no game in particular. Any other member is listed.</summary>
    public static readonly Dictionary<Type, string[]> CoreMembers = new()
    {
        [typeof(IGameEngine)] = ["GameKey", "GameId", "PlayAsync", "Cancel", "HandleAsync"],
        [typeof(GameResult)] = ["Completed", "Awards", "Unmasked", "SeatPoints", "Failed", "Highlights", "Accolades"],
        [typeof(NightContext)] = ["MaxHighlights", "MaxHighlightLength", "SetPlan", "StartGame", "SetScore", "AddHighlight", "Snapshot",
            "Set", "Add", "TryGet", "GetOrDefault", "Items"],
        [typeof(AiCalls)] = ["Plan", "All", "Get", "Request", "AddDefaults"],
        // A game keeps what lives as long as the room in GameMemory<T>(gameKey), never in a member of its own.
        [typeof(Models.Room)] =
        [
            "Code", "HostToken", "ContentPolicy", "State", "StageSeq", "Unmasked", "LastGoodbye", "LobbyDisconnectGrace",
            "ClaimHost", "ReleaseHost", "IsHost", "IsHostClaimed", "IsLeader", "IsCurrentConnection", "ConnectionOf",
            "AnyoneConnected", "AwaySeats", "SetConnected", "SetDisconnected", "GetDisconnectCount", "GetLobbyKey",
            "TryAddPlayer", "TryRemovePlayer", "TryRemoveDisconnected", "TryChangeCharacter", "TrySetReady", "TryStart", "Close", "IsClosed",
            "TryUpdateSettings", "TryGetPlayer", "TryGetSeat", "GetPlayerInfo", "GetRoster", "GetSeats",
            "Snapshot", "GetSnapshot", "SetState", "TryUpdateState", "RecordProgress", "ResetToLobby",
            "AssignSaboteur", "Eliminate", "ReviveAll", "GameMemory"
        ],
        // Room keeps who is connected here; like Room, it names no game.
        [typeof(Models.RoomPresence)] =
        [
            "HostClaimed", "HostConnected", "ClaimHost", "ReleaseHost", "IsConnected", "ConnectionOf", "DisconnectCount",
            "Connect", "Disconnect", "Forget"
        ]
    };

    private static readonly string[] SkippedFolders =
        ["bin", "obj", "game", "tools", "docs", "scripts", "wwwroot", "transcripts", "TuringTown.Tests", "TuringTown.Playground"];

    private readonly string _root;
    private readonly IReadOnlyList<string> _games;
    private readonly Dictionary<string, string> _declaredPlaces;
    private readonly List<string> _found = [];
    private readonly HashSet<string> _gameActions = [];

    private Boundaries(string root, Dictionary<string, string> declaredPlaces)
    {
        _root = root;
        _declaredPlaces = declaredPlaces;
        _games = Directory.GetDirectories(Path.Combine(root, "game", "src", "minigames"))
            .Select(d => Path.Combine(d, "data", "game.json"))
            .Where(File.Exists)
            .Select(f => JsonDocument.Parse(File.ReadAllText(f)).RootElement.GetProperty("id").GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<string> Games => _games;

    /// <summary>
    /// Every finding. <paramref name="declaredPlaces"/> (subject → game; the self-test uses them, the real scan passes none)
    /// say what belongs to a game before it has moved.
    /// </summary>
    public static (IReadOnlyList<string> Found, Boundaries Scan) Run(string root, Dictionary<string, string> declaredPlaces)
    {
        Boundaries scan = new(root, declaredPlaces);
        scan.Server();
        scan.Client();
        return (scan._found.Distinct().Order(StringComparer.Ordinal).ToArray(), scan);
    }

    /// <summary>Whether a <c>place</c> line still describes something outside its game's folder.</summary>
    public bool StillMisplaced(string subject, string game) => _misplaced.Contains($"{subject} {game}");

    private readonly HashSet<string> _misplaced = [];

    private void Add(string rule, string subject, string? obj = null) => _found.Add(obj is null ? $"{rule} {subject}" : $"{rule} {subject} {obj}");

    public static string Pascal(string id) => string.Concat(id.Split('-').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    // ---- Server ----

    private sealed record Unit(string Name, string File, string Code, IReadOnlyList<string> Literals);

    [GeneratedRegex(@"(?m)^(?:(?:public|internal|file|static|sealed|abstract|partial|readonly|unsafe)\s+)*(?:class|interface|enum|struct|record(?:\s+(?:struct|class))?)\s+([A-Z]\w*)")]
    private static partial Regex TopLevelType { get; }

    [GeneratedRegex(@"(?m)^\s*\.Add<\w+, \w+>\(\w+\.SectionName\)\)?;?[ \t\r]*$")]
    private static partial Regex RegistrationLine { get; }

    [GeneratedRegex(@"(?m)^\s*(?:using|namespace)\b[^\n]*$")]
    private static partial Regex UsingOrNamespace { get; }

    [GeneratedRegex(@"\b(?:global::)?TuringTown\.(?:Models|Services|Hubs|Controllers)\b")]
    private static partial Regex ProductNamespace { get; }

    [GeneratedRegex(@"\b[A-Za-z_]\w*\b")]
    private static partial Regex Identifier { get; }

    /// <summary>An action's name (<c>vote</c>, <c>rapid-answer</c>), as against a refusal message in the same class.</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$")]
    private static partial Regex ActionName { get; }

    private string? GameOfPath(string path)
    {
        Match m = Regex.Match(path, "^Services/Games/([A-Za-z0-9]+)/");
        return m.Success ? _games.FirstOrDefault(g => Pascal(g) == m.Groups[1].Value) : null;
    }

    private string? GameOfFileName(string path)
    {
        string name = Path.GetFileName(path);
        return _games.FirstOrDefault(g => name.StartsWith(Pascal(g), StringComparison.Ordinal));
    }

    private void Server()
    {
        List<Unit> units = [];
        Dictionary<string, string> fileOwner = [];
        foreach (string path in ServerFiles("*.cs"))
        {
            string rel = Path.GetRelativePath(_root, path).Replace('\\', '/');
            SourceText text = SourceText.CSharp(File.ReadAllText(path));
            units.AddRange(SplitUnits(rel, text));

            string? owner = GameOfPath(rel) ?? GameOfFileName(rel) ?? _declaredPlaces.GetValueOrDefault(rel);
            if (owner is null) continue;
            fileOwner[rel] = owner;
            if (GameOfPath(rel) != owner)
            {
                _misplaced.Add($"{rel} {owner}");
                if (GameOfFileName(rel) == owner) Add("place", rel, owner);
            }
        }

        Dictionary<string, string> typeOwner = [];
        foreach (Unit unit in units)
        {
            string? owner = fileOwner.GetValueOrDefault(unit.File) ?? _declaredPlaces.GetValueOrDefault(unit.Name);
            if (owner is null) continue;
            typeOwner[unit.Name] = owner;
            if (GameOfPath(unit.File) != owner && _declaredPlaces.ContainsKey(unit.Name)) _misplaced.Add($"{unit.Name} {owner}");
        }

        foreach (Unit unit in units.Where(u => typeOwner.ContainsKey(u.Name) && u.Name.EndsWith("Actions", StringComparison.Ordinal)))
            _gameActions.UnionWith(unit.Literals.Where(l => ActionName.IsMatch(l)).Except(CoreActions));

        string[] allStages = GameStageNames().Concat(NightStageNames()).Distinct().ToArray();
        string[] gameStages = GameStageNames().Except(CoreStages).ToArray();

        foreach (Unit unit in units)
        {
            string? owner = typeOwner.GetValueOrDefault(unit.Name);
            string code = unit.Name == "Program" ? RegistrationLine.Replace(unit.Code, "") : unit.Code;
            foreach ((string type, string game) in typeOwner)
            {
                if (game == owner || type == unit.Name || !Regex.IsMatch(code, $@"\b{type}\b")) continue;
                Add(owner is null ? "ref" : "cross", unit.Name, type);
            }

            // A stage is named through its stages class, never spelled out elsewhere; core never spells a game's.
            foreach (string literal in unit.Literals.Where(allStages.Contains).Where(l => !NotStages.Contains((unit.Name, l))))
            {
                if (owner is null && gameStages.Contains(literal)) Add("stage", unit.Name, literal);
                else if (!unit.Name.EndsWith("Stages", StringComparison.Ordinal)) Add("literal", unit.Name, literal);
            }
            if (owner is not null) continue;

            string names = ProductNamespace.Replace(UsingOrNamespace.Replace(code, ""), "");
            foreach (Match m in Identifier.Matches(names))
                if (_games.Any(g => m.Value.Contains(Pascal(g), StringComparison.Ordinal)) && !typeOwner.ContainsKey(m.Value))
                    Add("name", unit.Name, m.Value);

            foreach (string literal in unit.Literals)
            {
                if (_games.Contains(literal)) Add("id", unit.Name, literal);
                if (_gameActions.Contains(literal)) Add("action", unit.Name, literal);
            }
        }

        Prompts(units, typeOwner);
        Members();
    }

    private IEnumerable<string> ServerFiles(string pattern) =>
        Directory.EnumerateFiles(_root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(_root, f).Split(Path.DirectorySeparatorChar)
                .Any(part => SkippedFolders.Contains(part) || part.StartsWith('.')));

    private static IEnumerable<Unit> SplitUnits(string file, SourceText text)
    {
        List<(int Start, string Name)> starts = [];
        foreach (Match m in TopLevelType.Matches(text.Code))
        {
            int start = m.Index;
            // Attributes on the lines just above belong to the type.
            while (start > 0)
            {
                int lineStart = text.Code.LastIndexOf('\n', start - 2) + 1;
                if (text.Code[lineStart] != '[') break;
                start = lineStart;
            }
            starts.Add((start, m.Groups[1].Value));
        }

        // Top-level statements (Program.cs) belong to Program.
        if (Path.GetFileName(file) == "Program.cs" && starts.Count > 0)
            yield return MakeUnit("Program", 0, starts[0].Start);

        for (int i = 0; i < starts.Count; i++)
            yield return MakeUnit(starts[i].Name, starts[i].Start, i + 1 < starts.Count ? starts[i + 1].Start : text.Code.Length);

        Unit MakeUnit(string name, int from, int to) => new(name, file, text.Code[from..to],
            text.Literals.Where(l => l.Position >= from && l.Position < to).Select(l => l.Text).ToArray());
    }

    /// <summary>A prompt belongs to the one game whose code names it; it should then live in that game's folder.</summary>
    private void Prompts(IReadOnlyList<Unit> units, Dictionary<string, string> typeOwner)
    {
        foreach (string path in ServerFiles("*.md").Where(p => Path.GetFileName(Path.GetDirectoryName(p)) == "Prompts"))
        {
            string rel = Path.GetRelativePath(_root, path).Replace('\\', '/');
            string name = Path.GetFileNameWithoutExtension(path);
            string?[] users = units.Where(u => u.Literals.Contains(name)).Select(u => typeOwner.GetValueOrDefault(u.Name)).Distinct().ToArray();
            if (users is [{ } game] && GameOfPath(rel) != game)
            {
                Add("place", rel, game);
                _misplaced.Add($"{rel} {game}");
            }
        }
    }

    private void Members()
    {
        foreach ((Type type, string[] allowed) in CoreMembers)
        {
            // Internal members count too: a game's vocabulary on Room is as much a leak when only the server sees it.
            IEnumerable<string> names = type
                .GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(Visible)
                .Where(m => m is not MethodInfo { IsSpecialName: true } and not ConstructorInfo)
                .Select(m => m.Name)
                .Where(n => !n.Contains('<') && n is not ("Equals" or "GetHashCode" or "ToString" or "Deconstruct"));
            foreach (string name in names.Distinct().Except(allowed)) Add("member", $"{type.Name}.{name}");
        }

        static bool Visible(MemberInfo m) => m switch
        {
            MethodBase b => b.IsPublic || b.IsAssembly || b.IsFamilyOrAssembly,
            FieldInfo f => f.IsPublic || f.IsAssembly || f.IsFamilyOrAssembly,
            PropertyInfo p => p.GetMethod is { } g ? Visible(g) : p.SetMethod is { } s && Visible(s),
            EventInfo e => e.AddMethod is { } a && Visible(a),
            Type t => t.IsNestedPublic || t.IsNestedAssembly,
            _ => false
        };
    }

    // ---- Client ----

    [GeneratedRegex(@"(?:\bfrom\s*|\bimport\s*\(?\s*)(['""])([^'""]+)\1")]
    private static partial Regex ImportPath { get; }

    [GeneratedRegex(@"\binvoke\(\s*['""](\w+)['""]")]
    private static partial Regex Invoke { get; }

    [GeneratedRegex(@"(?m)^\s*([a-z][a-z0-9_]*)\s*:\s*\{\s*file\s*:")]
    private static partial Regex TrackKey { get; }

    private string? GameOfClient(string rel)
    {
        Match m = Regex.Match(rel, "^minigames/([a-z0-9-]+)/");
        return m.Success && _games.Contains(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }

    private void Client()
    {
        string src = Path.Combine(_root, "game", "src");
        var files = Directory.EnumerateFiles(src, "*.js", SearchOption.AllDirectories)
            .Select(f => (Rel: Path.GetRelativePath(src, f).Replace('\\', '/'), Text: SourceText.JavaScript(File.ReadAllText(f))))
            .OrderBy(f => f.Rel, StringComparer.Ordinal)
            .ToArray();

        string[] gameStages = GameStageNames().Except(CoreStages).ToArray();

        Dictionary<string, string> keyOwner = [];
        foreach ((string rel, SourceText text) in files)
            if (GameOfClient(rel) is { } game)
                foreach (Match m in TrackKey.Matches(text.NoComments))
                    keyOwner[m.Groups[1].Value] = game;

        foreach ((string rel, SourceText text) in files)
        {
            string? owner = GameOfClient(rel);
            foreach (Match m in ImportPath.Matches(text.NoComments))
            {
                string target = m.Groups[2].Value;
                if (!target.StartsWith('.')) continue;
                string resolved = Path.GetRelativePath(src, Path.GetFullPath(Path.Combine(src, Path.GetDirectoryName(rel)!, target))).Replace('\\', '/');
                if (GameOfClient(resolved) is { } game && game != owner) Add(owner is null ? "import" : "cross", rel, resolved);
            }

            // A game's actions go through Act: any other hub call is a night command, or a method that does not exist.
            foreach (Match m in Invoke.Matches(text.NoComments))
                if (!CoreHubMethods.Contains(m.Groups[1].Value)) Add("invoke", rel, m.Groups[1].Value);

            foreach ((_, string literal) in text.Literals)
            {
                if (keyOwner.TryGetValue(literal, out string? keyGame) && keyGame != owner) Add("borrow", rel, literal);
                if (owner is not null) continue;
                if (_games.Contains(literal)) Add("id", rel, literal);
                if (gameStages.Contains(literal)) Add("stage", rel, literal);
                if (_gameActions.Contains(literal)) Add("action", rel, literal);
            }
        }

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(src, "narration", "manifest.json")));
        foreach (JsonElement entry in manifest.RootElement.EnumerateArray())
            if (!CoreNarrationCategories.Contains(entry.GetProperty("category").GetString()))
                Add("narration", entry.GetProperty("key").GetString()!);
    }

    /// <summary>The stages the games send (not the night's), from the wire baseline <c>Baselines/stages.txt</c>.</summary>
    private IEnumerable<string> GameStageNames() => WireStages().Where(p => _games.Contains(p.GameId)).Select(p => p.Stage).Distinct();

    /// <summary>The night's own stages, from the same baseline.</summary>
    private IEnumerable<string> NightStageNames() => WireStages().Where(p => !_games.Contains(p.GameId)).Select(p => p.Stage).Distinct();

    private IEnumerable<(string GameId, string Stage)> WireStages() =>
        File.ReadAllLines(Path.Combine(_root, "TuringTown.Tests", "Baselines", "stages.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split(' '))
            .Select(p => (p[0], p[1]));
}
