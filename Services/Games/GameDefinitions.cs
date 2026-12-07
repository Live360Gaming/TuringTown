using System.Reflection;
using System.Text.Json;

namespace TuringTown.Services.Games;

/// <summary>
/// One game's definition, from <c>game/src/minigames/&lt;id&gt;/data/game.json</c>.
/// </summary>
/// <param name="Name">The title the screens and the planner use.</param>
/// <param name="Planner">What the AI planner is told about the game (its rules and how it scores), or null.</param>
/// <param name="Enabled">The <c>"enabled"</c> flag (true when missing): whether a night may play the game.</param>
public sealed record GameDefinition(string Id, string Name, string? Planner, bool Enabled);

/// <summary>
/// The games' definitions, <c>game/src/minigames/&lt;id&gt;/data/game.json</c>, embedded in the server. A definition's
/// <c>"enabled"</c> flag turns the game on or off; a game with no definition is enabled.
/// </summary>
public sealed class GameDefinitions
{
    private readonly IReadOnlyDictionary<string, GameDefinition> _byId;
    private readonly bool _forceEnabled;

    public GameDefinitions(IEnumerable<GameDefinition> definitions, bool forceEnabled = false)
    {
        _byId = definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        _forceEnabled = forceEnabled;
    }

    /// <summary>The definitions from the embedded game.json files.</summary>
    public static GameDefinitions FromEmbeddedData() => new(ReadEmbedded());

    /// <summary>The embedded definitions with every game enabled, whatever the data says (for tests).</summary>
    public static GameDefinitions AllEnabled() => new(ReadEmbedded(), forceEnabled: true);

    public GameDefinition? Find(string gameId) => _byId.GetValueOrDefault(gameId);

    public bool IsEnabled(string gameId) => _forceEnabled || (Find(gameId)?.Enabled ?? true);

    private static IEnumerable<GameDefinition> ReadEmbedded()
    {
        Assembly assembly = typeof(GameDefinitions).Assembly;
        foreach (string resource in assembly.GetManifestResourceNames().Where(n => n.Contains(".minigames.") && n.EndsWith(".game.json")))
        {
            using Stream stream = assembly.GetManifestResourceStream(resource)!;
            using JsonDocument doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;
            string id = root.GetProperty("id").GetString() ?? throw new InvalidOperationException($"{resource} has no id.");
            string name = root.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? id : id;
            string? planner = root.TryGetProperty("planner", out JsonElement p) ? p.GetString() : null;
            bool enabled = !root.TryGetProperty("enabled", out JsonElement flag) || flag.GetBoolean();
            yield return new GameDefinition(id, name, planner, enabled);
        }
    }
}
