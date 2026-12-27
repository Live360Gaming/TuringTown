using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// What the narrator is given for one matchup: the prompt and the answers, by an id that means nothing elsewhere.
/// <b>Never who wrote one</b>, so its line cannot hint at a bot. <paramref name="Said"/> are its earlier lines this game.
/// </summary>
public sealed record WittyNarratorRequest(Guid GameId, string Prompt, IReadOnlyList<WittyEntry> Answers, IReadOnlyList<string> Said, int MaxLength, ContentPolicy Policy);

/// <summary>
/// The voice that says something funny about the room's favourite answer. It is <b>not</b> a player. It writes a line for
/// each answer while the room votes; the engine shows only the favourite's, after the vote. See docs/witty-bits.md.
/// </summary>
public interface IWittyNarrator
{
    /// <summary>A line per answer id. An answer it has nothing good for is left out.</summary>
    Task<IReadOnlyDictionary<string, string>> WriteAsync(WittyNarratorRequest request, CancellationToken ct);
}

/// <summary>Offline: writes nothing, so the engine uses <see cref="CannedQuips"/>.</summary>
public sealed class SilentWittyNarrator : IWittyNarrator
{
    public static IReadOnlyDictionary<string, string> Nothing { get; } = new Dictionary<string, string>();

    public Task<IReadOnlyDictionary<string, string>> WriteAsync(WittyNarratorRequest request, CancellationToken ct) => Task.FromResult(Nothing);
}

/// <summary>Remarks that suit any answer, for when the narrator has no line of its own: the answer, quoted, and one of these.</summary>
public static class CannedQuips
{
    internal static readonly string[] Remarks =
    [
        "I have so many questions.",
        "I will be thinking about that all night.",
        "Somebody call my mother.",
        "And everyone just went along with it.",
        "Put that on a T-shirt.",
        "I laughed. Then I worried.",
        "Please, nobody try this at home.",
        "My lawyer says no comment.",
        "I wish I could unhear that.",
        "Honestly? I was going to say that.",
        "Write that down. Then burn it.",
        "Nobody in this room looks sorry.",
        "I'd pay to see it. Not much, but I'd pay.",
        "This is why we can't have nice things.",
        "Read that one again. Slowly.",
        "Somewhere, an English teacher just sighed."
    ];

    /// <summary>A remark on <paramref name="answer"/> that is not in <paramref name="said"/>, or null when all have been used.</summary>
    public static string? For(string answer, IReadOnlyCollection<string> said, IRandomSource random)
    {
        string[] fresh = Remarks.Where(r => !said.Any(s => s.EndsWith(r, StringComparison.Ordinal))).ToArray();
        if (fresh.Length == 0) return null;
        string quoted = answer.Trim().Trim('"').TrimEnd();
        if (quoted.Length == 0) return null;
        if (char.IsLetterOrDigit(quoted[^1])) quoted += ".";
        return $"\"{quoted}\" {random.Pick(fresh)}";
    }
}

/// <summary>The last check on a narrator line, before the chat and content filters.</summary>
public static partial class NarratorGuard
{
    // What wrote an answer is the secret of the night, so the narrator never brings it up. An answer about a robot is only
    // that: its line may use the answer's own words.
    [GeneratedRegex(@"\b(a\.?i\.?|bots?|chat-?bots?|robots?|robotic|androids?|computers?|algorithms?|chatgpt|humans?|language models?|auto-?generated)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhatWroteIt { get; }

    /// <summary>The line, tidied, or null when it may not be shown. <paramref name="answer"/> is what it is about, and
    /// <paramref name="aliases"/> are the players': it never names one.</summary>
    public static string? Check(string? line, string answer, int maxLength, IReadOnlyList<string> aliases)
    {
        string tidy = PromptText.NormalizeDashes((line ?? "").Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u201C', '"').Replace('\u201D', '"'));
        if (ChatFilter.Check(tidy, maxLength, out string clean) != ChatCheck.Ok) return null;
        HashSet<string> own = [.. WhatWroteIt.Matches(answer).Select(Word)];
        if (WhatWroteIt.Matches(clean).Any(m => !own.Contains(Word(m)))) return null;
        return NamesAny(clean, aliases) ? null : clean;
    }

    public static bool NamesAny(string text, IReadOnlyList<string> aliases) =>
        aliases.Any(a => a.Length > 0 && text.Contains(a, StringComparison.OrdinalIgnoreCase));

    /// <summary>One form for "Robot" and "robots", and for "AI" and "A.I.".</summary>
    private static string Word(Match match) => match.Value.Replace(".", "").ToLowerInvariant().TrimEnd('s');
}

/// <summary>The narrator on Azure AI Foundry. Wrap it in <see cref="FallbackWittyNarrator"/>.</summary>
public sealed class FoundryWittyNarrator(ILlmClient llm, BotPrompts prompts, IOptions<AiOptions> options) : IWittyNarrator
{
    public async Task<IReadOnlyDictionary<string, string>> WriteAsync(WittyNarratorRequest request, CancellationToken ct)
    {
        string[] ids = request.Answers.Where(a => !a.Missing).Select(a => a.Id).ToArray();
        if (ids.Length == 0) return SilentWittyNarrator.Nothing;

        string canary = PromptCanary.For(request.GameId);
        string system = prompts.Render("witty-narrator-system", new Dictionary<string, string>
        {
            ["canary"] = canary,
            ["max_length"] = request.MaxLength.ToString(),
            ["tone"] = prompts.Tone(request.Policy)
        });
        string user = prompts.Render("witty-narrator-task", new Dictionary<string, string>
        {
            ["prompt"] = PromptJson.Serialize(PromptText.Sanitize(request.Prompt, 200)),
            ["answers"] = PromptJson.Serialize(request.Answers.Where(a => !a.Missing).Select(a => new { id = a.Id, text = PromptText.Sanitize(a.Text, 100) })),
            ["said"] = PromptJson.Serialize(request.Said.TakeLast(12).Select(s => PromptText.Sanitize(s, 200)))
        });

        JsonObject line = AgentJson.Object(("id", AgentJson.Enum(ids)), ("line", AgentJson.String()));
        JsonObject schema = AgentJson.Object(("lines", new JsonObject { ["type"] = "array", ["items"] = line }));
        LlmResult result = await llm.CompleteAsync(options.Value.Calls.Request(WittyBitsAiCalls.WittyNarrator, system, user,
            LlmJsonSchema.Of("witty_narrator", schema), request.GameId.ToString("N")), ct);

        Dictionary<string, string> lines = [];
        foreach (JsonElement entry in AgentJson.Parse(result.Text).GetProperty("lines").EnumerateArray())
        {
            string? id = entry.GetProperty("id").GetString();
            string? text = entry.GetProperty("line").GetString()?.Trim();
            if (id is null || !ids.Contains(id) || string.IsNullOrEmpty(text) || BotOutputGuard.IsBad(text, canary, system)) continue;
            lines.TryAdd(id, text);
        }
        return lines;
    }
}

/// <summary>A narrator that is slow or fails has nothing to say.</summary>
public sealed class FallbackWittyNarrator(IWittyNarrator inner, TimeSpan timeout, ILogger logger) : IWittyNarrator
{
    public async Task<IReadOnlyDictionary<string, string>> WriteAsync(WittyNarratorRequest request, CancellationToken ct)
    {
        AiAttempt<IReadOnlyDictionary<string, string>> attempt = await AiFallback.TryAsync("witty_narrator", timeout, c => inner.WriteAsync(request, c), logger, ct);
        return attempt is { Ok: true, Value: { } lines } ? lines : SilentWittyNarrator.Nothing;
    }
}
