using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TuringTown.Models;

/// <summary>
/// The name of one stage, such as <c>Planning</c> or a game's own <c>Question</c>. It goes on the wire as the plain
/// string (the same JSON as the <see cref="Stage"/> enum today), and clients build scene keys from it
/// (<c>&lt;GameId&gt;&lt;Role&gt;&lt;Stage&gt;</c>), so it is one PascalCase word.
///
/// Core declares only the night's stages (<see cref="NightStages"/>). Each game declares its own in a constants class
/// of its own folder, so no core file has to know them. Not used yet: phase D1 of the game-independence plan moves
/// <see cref="GameState"/> onto it.
/// </summary>
[JsonConverter(typeof(StageIdJsonConverter))]
public readonly partial record struct StageId
{
    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex Valid { get; }

    public StageId(string value)
    {
        if (!IsValid(value)) throw new ArgumentException($"A stage id is one PascalCase word, not \"{value}\".", nameof(value));
        Value = value;
    }

    /// <summary>The stage's name, as sent to clients. Null only for <c>default(StageId)</c>.</summary>
    public string Value { get; }

    public static bool IsValid([NotNullWhen(true)] string? value) => value is not null && Valid.IsMatch(value);

    public override string ToString() => Value ?? string.Empty;
}

/// <summary>The stages the game night itself owns. Every other stage belongs to a game.</summary>
public static class NightStages
{
    public static readonly StageId Lobby = new("Lobby");
    public static readonly StageId Planning = new("Planning");
    public static readonly StageId Scoreboard = new("Scoreboard");
    public static readonly StageId Finale = new("Finale");

    public static IReadOnlyList<StageId> All { get; } = [Lobby, Planning, Scoreboard, Finale];
}

/// <summary>Writes a <see cref="StageId"/> as its plain string and reads one back, refusing a malformed name.</summary>
public sealed class StageIdJsonConverter : JsonConverter<StageId>
{
    public override StageId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (!StageId.IsValid(value)) throw new JsonException("A stage id must be a PascalCase string.");
        return new StageId(value);
    }

    public override void Write(Utf8JsonWriter writer, StageId value, JsonSerializerOptions options)
    {
        if (value.Value is null) throw new JsonException("default(StageId) names no stage and cannot be sent.");
        writer.WriteStringValue(value.Value);
    }
}
