using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Ai;

/// <summary>JSON helpers shared by the game-night agents.</summary>
internal static class AgentJson
{
    public static JsonElement Parse(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The model did not return valid JSON.", ex);
        }
    }

    public static JsonObject Object(params (string Name, JsonNode Schema)[] properties) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(properties.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Schema))),
        ["required"] = new JsonArray(properties.Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray()),
        ["additionalProperties"] = false
    };

    public static JsonObject String() => new() { ["type"] = "string" };

    public static JsonObject Boolean() => new() { ["type"] = "boolean" };

    public static JsonObject Enum(IEnumerable<string> values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) };
}

/// <summary>
/// The AI team's coach on Azure AI Foundry: picks the order of the night's games and a line for the TV, and, when the
/// host lets it, whether tonight has a Saboteur. The night checks the order (every game once) and falls back to a
/// random one, so a bad reply never stops a night.
/// </summary>
public sealed class FoundryGameNightPlanner(ILlmClient llm, BotPrompts prompts, IOptions<AiOptions> options) : IGameNightPlanner
{
    public async Task<GameNightPlan> PlanAsync(GameNightPlanRequest request, CancellationToken ct)
    {
        string system = prompts.Render("planner-system", new Dictionary<string, string> { ["tone"] = prompts.Tone(request.Policy) });
        string user = prompts.Render("planner-task", new Dictionary<string, string>
        {
            ["games"] = PromptJson.Serialize(request.Games.Select(g => new { id = g.GameId, title = g.Title, description = g.Description })),
            ["players"] = PromptJson.Serialize(request.Players.Select(p => PromptText.Sanitize(p, 40))),
            ["bot_count"] = request.BotCount.ToString(),
            ["saboteur"] = request.SaboteurAllowed ? prompts.Render("planner-saboteur", new Dictionary<string, string>()) : ""
        });

        string[] ids = request.Games.Select(g => g.GameId).ToArray();
        List<(string, JsonNode)> properties = [("order", new JsonObject { ["type"] = "array", ["items"] = AgentJson.Enum(ids) }), ("line", AgentJson.String())];
        // Asked only when the host let the AI decide; otherwise the schema has no such field.
        if (request.SaboteurAllowed) properties.Add(("saboteur", AgentJson.Boolean()));
        JsonObject schema = AgentJson.Object([.. properties]);

        AiCallOptions call = options.Value.Calls.Get(AiCalls.Plan);
        LlmResult result = await llm.CompleteAsync(
            new LlmCall("Plan", system, user, new LlmJsonSchema("night_plan", schema.ToJsonString()), call.ReasoningEffort, call.MaxOutputTokens, call.Timeout), ct);

        JsonElement root = AgentJson.Parse(result.Text);
        string[] order = root.GetProperty("order").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        string? line = root.GetProperty("line").GetString();
        if (line is not null && BotOutputGuard.IsBad(line, "", system)) line = null;
        bool? saboteur = request.SaboteurAllowed && root.TryGetProperty("saboteur", out JsonElement s)
            && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
        return new GameNightPlan(order, line) { Saboteur = saboteur };
    }
}
