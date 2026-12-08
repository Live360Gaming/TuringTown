using System.Text.RegularExpressions;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>Who may see a night fact.</summary>
public enum FactPrivacy
{
    /// <summary>Only server code. Never in a bot's <see cref="TeamContext"/>.</summary>
    ServerOnly,

    /// <summary>Also the AI team: it goes into every bot request's <see cref="TeamContext"/>.</summary>
    TeamContext
}

/// <summary>What a second write of a fact in the same night does.</summary>
public enum FactMerge
{
    /// <summary>The last write wins (a game played twice leaves its latest value).</summary>
    Replace,

    /// <summary>Each write adds an item; the oldest drop off past <see cref="NightFact{T}.MaxItems"/>.</summary>
    Append
}

/// <summary>
/// Something one game learns that another game may use later the same night. Facts are declared here in core, never in
/// a game's folder, so a dependency between games is always visible; declaring one is a documented exception to "a new
/// game touches only its own folders".
///
/// Any game may publish a fact and no game may need one: a reader always has a default for a missing fact, because the
/// game that would publish it may not be played, or may be played later. A fact lasts one night. It never holds a role,
/// a token or a private answer. Games read and write them through <see cref="NightContext"/>.
/// </summary>
public sealed partial class NightFact<T>
{
    [GeneratedRegex("^[a-z]+(-[a-z]+)*$")]
    private static partial Regex ValidKey { get; }

    private NightFact(string key, FactPrivacy privacy, FactMerge merge, int maxItems)
    {
        if (!ValidKey.IsMatch(key)) throw new ArgumentException($"A fact key is kebab-case, not \"{key}\".", nameof(key));
        Key = key;
        Privacy = privacy;
        Merge = merge;
        MaxItems = maxItems;
    }

    public string Key { get; }

    public FactPrivacy Privacy { get; }

    public FactMerge Merge { get; }

    /// <summary>For <see cref="FactMerge.Append"/>, the most items kept; 1 for <see cref="FactMerge.Replace"/>.</summary>
    public int MaxItems { get; }

    public static NightFact<T> Replace(string key, FactPrivacy privacy) => new(key, privacy, FactMerge.Replace, 1);

    public static NightFact<T> Append(string key, FactPrivacy privacy, int maxItems) =>
        maxItems < 1 ? throw new ArgumentOutOfRangeException(nameof(maxItems)) : new(key, privacy, FactMerge.Append, maxItems);

    public override string ToString() => Key;
}

/// <summary>Every fact a night can carry between games. See <see cref="NightFact{T}"/> for the rules.</summary>
public static class NightFacts
{
    /// <summary>
    /// Roughly when the humans in the room grew up, as decades with how many humans point to each. Shapes generated
    /// content so it suits the room. Server only.
    /// </summary>
    public static readonly NightFact<IReadOnlyList<EraCount>> RoomEras = NightFact<IReadOnlyList<EraCount>>.Replace("room-eras", FactPrivacy.ServerOnly);

    /// <summary>
    /// Something the whole room just saw, sanitised and capped, for the AI team's memory of the night. Written through
    /// <see cref="NightContext.AddHighlight"/>, which cleans the text.
    /// </summary>
    public static readonly NightFact<string> Highlights = NightFact<string>.Append("highlights", FactPrivacy.TeamContext, NightContext.MaxHighlights);
}
