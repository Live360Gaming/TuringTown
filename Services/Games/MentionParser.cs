using System.Globalization;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>Finds the players a chat line @mentions.</summary>
internal static class MentionParser
{
    /// <summary>
    /// The candidates a message @mentions: "@" followed by an alias exactly (any letter case). Unknown names are
    /// just text. At most <paramref name="max"/> count. Longer aliases are matched first, so "@Red Apple 2" is
    /// not read as "@Red Apple".
    /// </summary>
    public static IReadOnlyList<PlayerSeat> Find(string text, IEnumerable<PlayerSeat> candidates, int max)
    {
        char[] remaining = text.ToCharArray();
        List<PlayerSeat> found = [];

        foreach (PlayerSeat seat in candidates.OrderByDescending(s => s.Alias.Length))
        {
            if (found.Count >= max) break;
            if (IndexOfMention(remaining, seat.Alias) is not { } at) continue;

            found.Add(seat);
            // Blank the match out, so a shorter alias inside it is not found again.
            Array.Fill(remaining, ' ', at, seat.Alias.Length + 1);
        }

        return found;
    }

    /// <summary>
    /// Where "@alias" first stands on its own in <paramref name="text"/>: not inside a word or right after another "@"
    /// before it, and not running on into a word after it. A plain search rather than a regex built per alias (one per
    /// player per chat line).
    /// </summary>
    private static int? IndexOfMention(ReadOnlySpan<char> text, string alias)
    {
        int from = 0;
        while (from < text.Length)
        {
            int at = text[from..].IndexOf('@');
            if (at < 0) return null;
            at += from;
            ReadOnlySpan<char> rest = text[(at + 1)..];
            bool standsAlone = (at == 0 || !(IsWordChar(text[at - 1]) || text[at - 1] == '@'))
                               && rest.StartsWith(alias, StringComparison.OrdinalIgnoreCase)
                               && (rest.Length == alias.Length || !IsWordChar(rest[alias.Length]));
            if (standsAlone) return at;
            from = at + 1;
        }
        return null;
    }

    // What a regex's \w matches: letters, digits, marks and connector punctuation such as '_'.
    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
}
