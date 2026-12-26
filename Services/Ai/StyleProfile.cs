using System.Globalization;

namespace TuringTown.Services.Ai;

/// <summary>
/// How the humans in the room write, as numbers only, so a bot can blend in. The answers themselves reach a prompt
/// separately, as quoted data.
/// </summary>
public sealed record StyleProfile(int MedianLength, double LowercaseShare, double PunctuationRate, double EmojiShare)
{
    public static StyleProfile Empty { get; } = new(0, 0, 0, 0);

    /// <summary>Summarises what the humans wrote. Carries no ids, no names and none of the text.</summary>
    public static StyleProfile From(IEnumerable<string> humanTexts)
    {
        string[] texts = humanTexts.Select(t => PromptText.Sanitize(t, 200)).Where(t => t.Length > 0).ToArray();
        if (texts.Length == 0) return Empty;

        return new StyleProfile(
            Typical(texts.Select(t => t.Length)),
            texts.Count(t => !t.Any(char.IsUpper)) / (double)texts.Length,
            texts.Sum(t => t.Count(char.IsPunctuation)) / (double)texts.Sum(t => t.Length),
            texts.Count(HasEmoji) / (double)texts.Length);
    }

    /// <summary>
    /// The middle length, or 0 for none. Of an even number the shorter middle one: between "kale" and a whole sentence the
    /// short answer is the one that does not stand out.
    /// </summary>
    public static int Typical(IEnumerable<int> lengths)
    {
        int[] sorted = lengths.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[(sorted.Length - 1) / 2];
    }

    private static bool HasEmoji(string text) =>
        text.Any(c => char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherSymbol);
}
