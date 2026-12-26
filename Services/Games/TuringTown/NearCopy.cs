namespace TuringTown.Services.Games;

/// <summary>Whether a bot's answer is (almost) somebody else's: two near-identical cards side by side point at the bot.</summary>
public static class NearCopy
{
    /// <summary>
    /// True when <paramref name="botText"/> is a near copy of one of <paramref name="others"/>. Compares letters and digits
    /// only, ignoring case; an answer of three or more words is a copy when nearly all of its words appear in one other
    /// answer.
    /// </summary>
    public static bool IsNearCopy(string? botText, IEnumerable<string?> others)
    {
        string bot = Normalize(botText);
        if (bot.Length == 0) return false;
        string[] botWords = bot.Split(' ');

        foreach (string? text in others)
        {
            string other = Normalize(text);
            if (other.Length == 0) continue;
            if (other == bot) return true;
            if (botWords.Length < 3) continue;

            HashSet<string> words = [.. other.Split(' ')];
            int shared = botWords.Count(words.Contains);
            if (shared >= botWords.Length * 0.8) return true;
        }
        return false;
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        char[] chars = text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
