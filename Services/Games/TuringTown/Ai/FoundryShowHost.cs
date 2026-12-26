using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <summary>
/// The show host on Azure AI Foundry. It writes the game's prompts and, from the room's answers, the last one. The engine
/// checks both, so a bad reply only means built-in prompts. Wrap it in <see cref="FallbackShowHost"/>.
/// </summary>
public sealed class FoundryShowHost(ILlmClient llm, BotPrompts prompts, IOptions<AiOptions> options) : IShowHost
{
    public async Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct)
    {
        string system = SystemPrompt(request.Policy);
        string user = prompts.Render("show-task", new Dictionary<string, string>
        {
            ["count"] = request.Count.ToString(),
            ["seed"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4))
        });
        JsonObject schema = AgentJson.Object(("prompts", new JsonObject { ["type"] = "array", ["items"] = AgentJson.String() }));

        JsonElement root = AgentJson.Parse(await CallAsync(TuringTownAiCalls.Show, system, user, "prompts", schema, ct));
        return root.GetProperty("prompts").EnumerateArray()
            .Select(p => Clean(p.GetString()))
            .Where(p => p.Length > 0 && !BotOutputGuard.IsBad(p, "", system))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<string?> TopicAsync(TopicRequest request, CancellationToken ct)
    {
        string system = SystemPrompt(request.Policy);
        string user = prompts.Render("show-topic-task", new Dictionary<string, string>
        {
            ["answers"] = PromptJson.Serialize(request.Answers.Select(a => PromptText.Sanitize(a, 100)))
        });
        JsonObject schema = AgentJson.Object(("prompt", AgentJson.String()));

        JsonElement root = AgentJson.Parse(await CallAsync(TuringTownAiCalls.ShowTopic, system, user, "last_prompt", schema, ct));
        string prompt = Clean(root.GetProperty("prompt").GetString());
        return prompt.Length == 0 || BotOutputGuard.IsBad(prompt, "", system) ? null : prompt;
    }

    private string SystemPrompt(ContentPolicy policy) =>
        prompts.Render("show-system", new Dictionary<string, string> { ["tone"] = prompts.Tone(policy) });

    private async Task<string> CallAsync(AiCall kind, string system, string user, string name, JsonObject schema, CancellationToken ct) =>
        (await llm.CompleteAsync(options.Value.Calls.Request(kind, system, user, LlmJsonSchema.Of(name, schema)), ct)).Text;

    // One more than the limit, so a prompt that is too long is refused rather than cut mid-sentence.
    private static string Clean(string? text) =>
        PromptText.NormalizeDashes(PromptText.Sanitize(text?.ReplaceLineEndings(" "), TownPrompts.MaxLength + 1)).Trim();
}
