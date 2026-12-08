using System.Text.Json;

namespace TuringTown.Services.Ai;

/// <summary>
/// Turns data into JSON for a prompt. The default encoder escapes "&lt;", "&gt;" and quotes, so text typed by a player
/// can neither close a tag nor start a new line of instructions.
/// </summary>
public static class PromptJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Chat lines as <c>[{"from": alias, "text": ...}]</c>, with invisible characters removed.</summary>
    public static string Lines(IEnumerable<ChatLine> lines) =>
        Serialize(lines.Select(l => new { from = l.Alias, text = PromptText.Sanitize(l.Text, 300) }));
}
