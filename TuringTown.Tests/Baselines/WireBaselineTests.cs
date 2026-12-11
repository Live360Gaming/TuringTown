using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TuringTown.Hubs;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Services.Storage;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// Pins the contracts clients and deployments depend on, so a change shows up in review (see Baseline): which data type
/// each stage of each game sends, the JSON shape of every type a client receives, the hub's methods and events, and
/// every settings key with its value.
/// </summary>
public partial class WireBaselineTests
{
    /// <summary>The JSON options SignalR and the controllers use (web defaults, enums as strings).</summary>
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    /// <summary>What a client receives besides a stage's data: the state itself, joins, roster, chat, progress and secrets.</summary>
    private static readonly Type[] CoreTypes =
    [
        typeof(GameState), typeof(JoinResult), typeof(RoomSnapshot), typeof(PlayerInfo), typeof(ChatMessage), typeof(ProgressInfo),
        typeof(SecretInfo), typeof(YourTurn)
    ];

    private const string StagesFile = "stages.txt";
    private const string SchemasFile = "wire-schemas.txt";

    // ---------------------------------------------------------------- stages and their data

    /// <summary>
    /// A whole night (every game, the AI's order) sends, for each stage, only the data type the golden file names for
    /// it. Updating merges what this run saw into the file, so a stage a run happened to skip stays listed, and drops a
    /// line whose stage no longer exists in any <c>*Stages</c> class.
    /// </summary>
    [Fact]
    public async Task Every_stage_sends_the_data_type_the_baseline_names()
    {
        await using NightRun run = new([]);
        await run.PlayAsync();

        SortedSet<string> seen = new(run.States.Select(StageLine), StringComparer.Ordinal);
        SortedSet<string> golden = new(Lines(Baseline.Read(StagesFile)), StringComparer.Ordinal);

        if (Baseline.Updating)
        {
            // Lines added by hand (a stage a run where nobody acts never reaches) are kept while their stage exists, and so
            // are the comments.
            golden.RemoveWhere(l => !KnownStages.Value.Contains(l.Split(' ')[1]));
            golden.UnionWith(seen);
            string[] comments = (Baseline.Read(StagesFile) ?? "").Split('\n').Where(l => l.StartsWith('#')).ToArray();
            Baseline.Write(StagesFile, string.Join('\n', comments.Concat(golden)) + "\n");
            return;
        }

        Assert.True(golden.Count > 0, $"There is no golden file Baselines/{StagesFile}. Run the tests with {Baseline.UpdateVariable}=1 to write it.");
        string[] unknown = seen.Except(golden).ToArray();
        Assert.True(unknown.Length == 0, $"A stage sent data the baseline does not list (Baselines/{StagesFile}):\n{string.Join('\n', unknown)}");

        // Every registered game played, so each must be in the file.
        foreach (IGameModule module in run.Catalog.Modules)
            Assert.Contains(golden, l => l.StartsWith(module.GameId + " ", StringComparison.Ordinal));
    }

    /// <summary>Every stage name the server declares: the constants of each <c>*Stages</c> class.</summary>
    private static readonly Lazy<HashSet<string>> KnownStages = new(() => typeof(NightStages).Assembly.GetTypes()
        .Where(t => t.IsAbstract && t.IsSealed && t.Name.EndsWith("Stages", StringComparison.Ordinal))
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal));

    /// <summary>A line of the golden file names a stage that no longer exists: regenerating would drop it.</summary>
    [Fact]
    public void Every_stage_in_the_baseline_still_exists()
    {
        string[] gone = Lines(Baseline.Read(StagesFile)).Where(l => !KnownStages.Value.Contains(l.Split(' ')[1])).ToArray();
        Assert.True(gone.Length == 0, $"Baselines/{StagesFile} lists stages that no longer exist; regenerate it with {Baseline.UpdateVariable}=1:\n{string.Join('\n', gone)}");
    }

    private static string StageLine(GameState state) => $"{state.GameId} {state.Stage} {state.Data?.GetType().Name ?? "none"}";

    private static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.StartsWith('#'));

    /// <summary>The JSON Schema of every type a client receives: the core types and every stage's data type.</summary>
    [Fact]
    public void The_json_a_client_receives_keeps_its_shape()
    {
        Assembly app = typeof(GameState).Assembly;
        IEnumerable<Type> dataTypes = Lines(Baseline.Read(StagesFile))
            .Select(l => l.Split(' ')[2])
            .Where(n => n != "none")
            .Distinct()
            .Select(n => app.GetTypes().Single(t => t.Name == n && !t.IsNested));

        StringBuilder text = new();
        foreach (Type type in CoreTypes.Concat(dataTypes).Distinct().OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            JsonNode schema = Wire.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
            {
                // The stage is written as its name. Which names a game uses is pinned by the stage list above, so the
                // enum's own value list (which changes whenever any game adds a stage) is left out here.
                TransformSchemaNode = (context, node) =>
                    context.PropertyInfo?.Name == "stage" ? new JsonObject { ["type"] = "string" } : node
            });
            text.Append("## ").Append(type.Name).Append('\n')
                .Append(schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true })).Append("\n\n");
        }

        Baseline.Match(SchemasFile, text.ToString());
    }

    // ---------------------------------------------------------------- the hub

    /// <summary>The hub's methods (what clients may call) and the events the server sends (what clients listen to).</summary>
    [Fact]
    public void The_hub_keeps_its_methods_and_events()
    {
        StringBuilder text = new("# Methods a client can call on /hubs/game\n");
        foreach (MethodInfo method in typeof(GameHub).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .Where(m => !m.IsSpecialName)
                     .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.GetParameters().Length))
        {
            string parameters = string.Join(", ", method.GetParameters().Select(p => $"{TypeName(p.ParameterType)} {p.Name}"));
            text.Append($"{method.Name}({parameters}): {TypeName(method.ReturnType)}\n");
        }

        text.Append("\n# Events the server sends\n");
        foreach (string name in ServerEvents()) text.Append(name).Append('\n');

        Baseline.Match("hub.txt", text.ToString());
    }

    /// <summary>The event names in every <c>SendAsync("...")</c> of the hub, the broadcaster and the room closer.</summary>
    private static IEnumerable<string> ServerEvents([CallerFilePath] string here = "")
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
        string[] sources = [Path.Combine(root, "Hubs", "GameHub.cs"), Path.Combine(root, "Services", "Games", "IRoomBroadcaster.cs"),
            Path.Combine(root, "Services", "RoomCloser.cs")];
        return sources.SelectMany(f => SendAsync().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct().OrderBy(n => n, StringComparer.Ordinal);
    }

    [GeneratedRegex("""SendAsync\("(\w+)"\s*[,)]""")]
    private static partial Regex SendAsync();

    [GeneratedRegex("(Key|Secret|Password|Token|Endpoint|Uri|Url|ConnectionString)$", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    private static string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) return TypeName(inner) + "?";
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[]";
        if (!type.IsGenericType) return type.Name;
        string name = type.Name[..type.Name.IndexOf('`')];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
    }

    // ---------------------------------------------------------------- settings

    /// <summary>
    /// The core settings sections the app binds (Foundry is left out: it only holds secrets). Each game's own section
    /// comes between the night's and the AI's, in registration order (<see cref="GameOptionsSection"/>).
    /// </summary>
    private static readonly (string Section, Type Options)[] SectionsBeforeGames =
        [("Game", typeof(GameOptions)), ("GameNight", typeof(GameNightOptions))];

    private static readonly (string Section, Type Options)[] SectionsAfterGames =
    [
        ("Ai", typeof(AiOptions)), ("Storage", typeof(StorageOptions)), ("ContentSafety", typeof(ContentSafetyOptions)),
        ("RateLimits", typeof(RateLimitOptions)), ("Season", typeof(SeasonOptions)), ("Speech", typeof(TuringTown.Services.Speech.SpeechOptions))
    ];

    /// <summary>
    /// Every settings key the app reads, written the way appsettings.json, user secrets and environment variables name
    /// it (<c>Ai:Calls:Chat:ReasoningEffort</c>), with the value the app ends up with from appsettings.json and the code
    /// defaults. A key that moves or disappears breaks a deployment's settings, so it must show up in review.
    /// </summary>
    [Fact]
    public void Every_settings_key_keeps_its_name_and_value()
    {
        // Not Development: that environment adds appsettings.Development.json and the developer's user secrets, which
        // must neither change this file nor ever be written into it.
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseEnvironment("Baseline"));
        List<string> lines = [];
        IEnumerable<(string, Type)> games = factory.Services.GetServices<GameOptionsSection>().Select(s => (s.Section, s.Options));
        foreach ((string section, Type type) in SectionsBeforeGames.Concat(games).Concat(SectionsAfterGames))
        {
            Type options = typeof(IOptions<>).MakeGenericType(type);
            object value = options.GetProperty("Value")!.GetValue(factory.Services.GetRequiredService(options))!;
            Flatten(section, value, lines);
        }

        Baseline.Match("settings.txt", string.Join('\n', lines) + "\n");
    }

    /// <summary>The bindable leaves of an options object: properties with a public setter, as configuration binds them.</summary>
    private static void Flatten(string path, object? value, List<string> lines)
    {
        switch (value)
        {
            case null:
                lines.Add($"{path} = (null)");
                return;
            case string or bool or Enum or TimeSpan or Uri:
            case IFormattable when value.GetType().IsPrimitive || value is decimal:
                string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                // A key or an address is never written down, only whether it is set.
                if (Secret().IsMatch(path) && text.Length > 0) text = "(set)";
                lines.Add($"{path} = {text}");
                return;
            case IDictionary dictionary:
                foreach (object key in dictionary.Keys.Cast<object>().OrderBy(k => k.ToString(), StringComparer.Ordinal))
                    Flatten($"{path}:{key}", dictionary[key], lines);
                return;
            case IEnumerable list:
                int i = 0;
                foreach (object? item in list) Flatten($"{path}:{i++}", item, lines);
                if (i == 0) lines.Add($"{path} = (empty)");
                return;
        }

        foreach (PropertyInfo property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod?.IsPublic == true && p.SetMethod?.IsPublic == true)
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
            Flatten($"{path}:{property.Name}", property.GetValue(value), lines);
    }
}
