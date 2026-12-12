using System.Text.RegularExpressions;
using TuringTown.Models;

namespace TuringTown.Services.Games;

public enum ChatCheck
{
    Ok,
    Empty,
    TooLong,
    ContactInfo,
    IntroducesName
}

/// <summary>
/// Keeps the chat anonymous: players are only ever their alias. This blocks the obvious ways of leaking who
/// you are (contact details, links, introducing yourself). It cannot catch an arbitrary real name; that is
/// covered by the bots' instructions and the content filter. See docs/game-flow.md.
/// </summary>
public static partial class ChatFilter
{
    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.IgnoreCase)]
    private static partial Regex Email { get; }

    [GeneratedRegex(@"(https?://|www\.)\S+|\b[a-z0-9-]+\.(com|net|org|io|gg|co|me|ly|tv)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Link { get; }

    // Seven or more digits, allowing spaces, dots, dashes and brackets between them.
    [GeneratedRegex(@"(\+?\d[\s().-]*){7,}")]
    private static partial Regex Phone { get; }

    [GeneratedRegex(@"\b(my (real |full |first |last )?name is|name['’]s|i am called|i['’]?m called|call me)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NameIntro { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    /// <summary>
    /// Trims and normalises <paramref name="text"/>, then checks it. <paramref name="cleaned"/> is what to post.
    /// </summary>
    public static ChatCheck Check(string? text, int maxLength, out string cleaned)
    {
        string value = new string((text ?? string.Empty).Where(c => !char.IsControl(c) || c == ' ').ToArray());
        cleaned = Whitespace.Replace(value, " ").Trim();

        if (cleaned.Length == 0) return ChatCheck.Empty;
        if (cleaned.Length > maxLength) return ChatCheck.TooLong;
        if (Email.IsMatch(cleaned) || Link.IsMatch(cleaned) || Phone.IsMatch(cleaned)) return ChatCheck.ContactInfo;
        if (NameIntro.IsMatch(cleaned)) return ChatCheck.IntroducesName;
        return ChatCheck.Ok;
    }

    /// <summary>
    /// A message the player can be shown for a failed check.
    /// </summary>
    public static string Describe(ChatCheck check) => check switch
    {
        ChatCheck.Empty => "Type something first.",
        ChatCheck.TooLong => "That message is too long.",
        ChatCheck.ContactInfo => "No contact details or links, stay anonymous.",
        ChatCheck.IntroducesName => "No names, you are only your alias here.",
        _ => "That message is not allowed."
    };
}

/// <summary>
/// Hook for content moderation (Azure AI Content Safety, see docs/content-policy.md). Applied to every chat
/// message, human or bot, with the room's policy.
/// </summary>
public interface IContentFilter
{
    Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct);

    /// <summary>
    /// Like <see cref="IsAllowedAsync"/>, for the game's own content: a bank's prompts, questions and categories, built in
    /// or generated, never a player's or a bot's words. A filter may remember its verdict for these, since the same texts
    /// come back game after game; it must never keep a player's text.
    /// </summary>
    Task<bool> IsGameContentAllowedAsync(string text, ContentPolicy policy, CancellationToken ct) => IsAllowedAsync(text, policy, ct);
}

public static class ContentFilterExtensions
{
    /// <summary>How many checks of one batch run at once (each is a call to the safety service when it is on).</summary>
    public const int MaxParallelChecks = 8;

    /// <summary>
    /// Checks every text, a few at a time rather than one after another (a game checks dozens of questions and options
    /// before it starts). The answers are in the order of <paramref name="texts"/>. With <paramref name="gameContent"/> the
    /// texts are the game's own content (see <see cref="IContentFilter.IsGameContentAllowedAsync"/>), never players' words.
    /// </summary>
    public static async Task<bool[]> CheckAllAsync(this IContentFilter filter, IReadOnlyList<string> texts, ContentPolicy policy, CancellationToken ct,
        bool gameContent = false)
    {
        bool[] allowed = new bool[texts.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, texts.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelChecks, CancellationToken = ct },
            async (i, token) => allowed[i] = gameContent
                ? await filter.IsGameContentAllowedAsync(texts[i], policy, token)
                : await filter.IsAllowedAsync(texts[i], policy, token));
        return allowed;
    }

    /// <summary>The items whose texts (all of them) pass the filter, in their order. See <see cref="CheckAllAsync"/>.</summary>
    public static async Task<List<T>> WhereAllowedAsync<T>(this IContentFilter filter, IReadOnlyList<T> items, Func<T, IEnumerable<string>> textsOf,
        ContentPolicy policy, CancellationToken ct, bool gameContent = false)
    {
        List<(int Item, string Text)> all = [.. items.SelectMany((item, i) => textsOf(item).Select(text => (i, text)))];
        bool[] verdicts = await filter.CheckAllAsync([.. all.Select(x => x.Text)], policy, ct, gameContent);
        HashSet<int> refused = [.. all.Where((_, k) => !verdicts[k]).Select(x => x.Item)];
        return [.. items.Where((_, i) => !refused.Contains(i))];
    }
}

/// <summary>
/// The default filter: lets everything through. <c>ContentSafety:Provider=Azure</c> swaps in Azure AI Content Safety.
/// </summary>
public sealed class AllowAllContentFilter : IContentFilter
{
    public Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct) => Task.FromResult(true);
}
