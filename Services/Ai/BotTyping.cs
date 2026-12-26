using System.Text.RegularExpressions;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// The slips a person makes typing on a phone, put into what a bot wrote: a dropped apostrophe, the wrong "your", a
/// neighbouring key, a doubled letter. It is dice and a word list, not the model: a model asked for typos overdoes them.
/// At most one slip in a message, and most messages have none, since too many would point at the bot as surely as none.
/// <para>
/// A game applies it to a card or a line <b>after</b> the checks that compare the exact words (a near copy, a bot quoting its
/// own answer), which a typo would slip past, and <b>before</b> the chat and content filters, which must see what the room sees.
/// </para>
/// </summary>
public static partial class BotTyping
{
    /// <summary>Rooms where at least this share of the answers has no capitals type loosely enough for a bot to never use apostrophes.</summary>
    private const double CasualLowercase = 0.3;

    // A room that uses capitals and this much punctuation types neatly: half as many slips there.
    private const double NeatLowercase = 0.2;
    private const double NeatPunctuation = 0.03;

    /// <summary>Letter slips only go into words at least this long; in a short one they read as another word, or as nothing.</summary>
    private const int MinSlipWord = 5;

    /// <param name="percent">How many messages in a hundred get a slip. Each bot has its own rate, up to a quarter more or less. 0 turns all of it off.</param>
    /// <param name="keep">Aliases, which stay exact wherever they appear.</param>
    /// <param name="keepEnding">Leaves the last word alone: in a joke that is the punchline.</param>
    public static string Type(string text, BotKey bot, StyleProfile room, double percent, int maxLength, IRandomSource random,
        IReadOnlyList<string>? keep = null, bool keepEnding = false)
    {
        if (percent <= 0 || text.Length == 0) return text;
        uint seed = BitConverter.ToUInt32(bot.BotId.ToByteArray(), 4);

        // Half the bots never bother with apostrophes, in a room where that is nothing special.
        string typed = text;
        if (seed % 2 == 0 && room.MedianLength > 0 && room.LowercaseShare >= CasualLowercase)
        {
            foreach (Match word in Words(typed, keep, false).AsEnumerable().Reverse())
                if (Apostrophes.Contains(Straight(word.Value))) typed = Replace(typed, word, Straight(word.Value).Replace("'", ""));
        }

        double rate = percent * (0.75 + seed / 2 % 51 / 100.0);
        if (room.MedianLength > 0 && room.LowercaseShare < NeatLowercase && room.PunctuationRate >= NeatPunctuation) rate /= 2;
        return random.NextDouble() * 100 < rate ? Slip(typed, maxLength, random, keep, keepEnding) : typed;
    }

    /// <summary>One slip in <paramref name="text"/>, or the text as it is when there is nothing in it to get wrong.</summary>
    internal static string Slip(string text, int maxLength, IRandomSource random, IReadOnlyList<string>? keep = null, bool keepEnding = false)
    {
        Match[] words = Words(text, keep, keepEnding);
        List<(int Weight, Func<string?> Make)> kinds =
        [
            (35, () => DropApostrophe(text, words, random)),
            (25, () => WrongWord(text, words, random)),
            (25, () => LetterSlip(text, words, random, WrongKey)),
            (15, () => LetterSlip(text, words, random, WrongCount))
        ];

        while (kinds.Count > 0)
        {
            int roll = random.Next(kinds.Sum(k => k.Weight));
            int at = 0;
            while (roll >= kinds[at].Weight) roll -= kinds[at++].Weight;
            string? slipped = kinds[at].Make();
            // A slip must never make a rude word out of an innocent one ("shirt", "count").
            if (slipped is not null && slipped != text && slipped.Length <= maxLength && Rude.Count(slipped) <= Rude.Count(text)) return slipped;
            kinds.RemoveAt(at);
        }
        return text;
    }

    // ---------------------------------------------------------------- the kinds of slip (null: nothing here to get wrong)

    private static string? DropApostrophe(string text, Match[] words, IRandomSource random)
    {
        Match[] found = [.. words.Where(w => Apostrophes.Contains(Straight(w.Value)))];
        return found.Length == 0 ? null : Swap(text, random.Pick(found), w => Straight(w).Replace("'", ""));
    }

    /// <summary>A real word that is the wrong one, as autocorrect and hurry leave behind.</summary>
    private static string? WrongWord(string text, Match[] words, IRandomSource random)
    {
        Match[] found = [.. words.Where(w => WrongWords.ContainsKey(Straight(w.Value)) && !w.Value.Skip(1).Any(char.IsUpper))];
        return found.Length == 0 ? null : Swap(text, random.Pick(found), w => WrongWords[Straight(w)]);
    }

    private static string? LetterSlip(string text, Match[] words, IRandomSource random, Func<string, IRandomSource, string> slip)
    {
        // Not a name or an abbreviation: a capital anywhere but at the start of the text.
        Match[] found = [.. words.Where(w => w.Length >= MinSlipWord && !Straight(w.Value).Contains('\'')
            && !w.Value.Skip(1).Any(char.IsUpper) && (w.Index == 0 || !char.IsUpper(w.Value[0])))];
        return found.Length == 0 ? null : Swap(text, random.Pick(found), w => slip(w, random));
    }

    /// <summary>Two letters the wrong way round, or the key next to the right one. The first letter is always right.</summary>
    private static string WrongKey(string word, IRandomSource random)
    {
        int at = random.Next(1, word.Length - 1);
        if (random.Next(2) == 0 && word[at] != word[at + 1])
            return word[..at] + word[at + 1] + word[at] + word[(at + 2)..];
        return Neighbours.TryGetValue(word[at], out string? near) ? word[..at] + near[random.Next(near.Length)] + word[(at + 1)..] : word;
    }

    /// <summary>A letter typed twice, or left out.</summary>
    private static string WrongCount(string word, IRandomSource random)
    {
        int at = random.Next(1, word.Length - 1);
        return random.Next(2) == 0 ? word[..at] + word[at] + word[at..] : word[..at] + word[(at + 1)..];
    }

    // ---------------------------------------------------------------- words

    /// <summary>The words that may be mistyped: not a number or part of one, not an @mention, not an alias.</summary>
    private static Match[] Words(string text, IReadOnlyList<string>? keep, bool keepEnding)
    {
        List<(int From, int To)> safe = [];
        foreach (string alias in keep ?? [])
        {
            if (alias.Length == 0) continue;
            for (int i = text.IndexOf(alias, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(alias, i + alias.Length, StringComparison.OrdinalIgnoreCase))
                safe.Add((i, i + alias.Length));
        }
        Match[] words = [.. Word.Matches(text).Where(w => !safe.Any(s => w.Index < s.To && s.From < w.Index + w.Length))];
        return keepEnding && words.Length > 0 ? words[..^1] : words;
    }

    private static string Swap(string text, Match word, Func<string, string> change)
    {
        string changed = change(word.Value);
        if (changed.Length > 0 && char.IsUpper(word.Value[0])) changed = char.ToUpperInvariant(changed[0]) + changed[1..];
        return Replace(text, word, changed);
    }

    /// <summary>With the curly apostrophe a model or a phone types as the plain one.</summary>
    private static string Straight(string word) => word.Replace('\u2019', '\'');

    private static string Replace(string text, Match word, string with) => text[..word.Index] + with + text[(word.Index + word.Length)..];

    [GeneratedRegex(@"(?<![\p{L}\p{N}@'\u2019])\p{L}[\p{L}'\u2019]*(?![\p{L}\p{N}])")]
    private static partial Regex Word { get; }

    // Matched anywhere in a word, so only more matches than before count: "grass" and "cocktail" are fine as they are.
    [GeneratedRegex("fuck|shit|cunt|cock|dick|bitch|slut|whore|rape|nigg|fag|tits|arse|cum|porn|peni|piss|anal|anus|dyke|spic|kike|twat|wank|puss|nazi|coon|homo|sex|boob|crap|damn|bastard|hell|retard|semen|orgasm|(?<![a-z])ass", RegexOptions.IgnoreCase)]
    private static partial Regex Rude { get; }

    // Only the ones people really leave the apostrophe out of. Not "she'll" or "we'll", which turn into other words.
    private static readonly HashSet<string> Apostrophes = new(StringComparer.OrdinalIgnoreCase)
    {
        "don't", "can't", "won't", "didn't", "doesn't", "isn't", "wasn't", "aren't", "couldn't", "wouldn't", "shouldn't", "haven't",
        "hasn't", "i'm", "i've", "that's", "what's", "it's", "they're", "you're", "let's", "here's", "there's", "who's"
    };

    private static readonly Dictionary<string, string> WrongWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["your"] = "you're", ["you're"] = "your", ["its"] = "it's", ["then"] = "than", ["than"] = "then", ["too"] = "to",
        ["their"] = "there", ["they're"] = "their", ["definitely"] = "defiantly", ["lose"] = "loose", ["quite"] = "quiet",
        ["probably"] = "probly", ["tomorrow"] = "tommorow", ["weird"] = "wierd", ["really"] = "realy", ["because"] = "becuase"
    };

    private static readonly Dictionary<char, string> Neighbours = new()
    {
        ['a'] = "s", ['b'] = "vn", ['c'] = "xv", ['d'] = "sf", ['e'] = "wr", ['f'] = "dg", ['g'] = "fh", ['h'] = "gj", ['i'] = "uo",
        ['j'] = "hk", ['k'] = "jl", ['l'] = "k", ['m'] = "n", ['n'] = "bm", ['o'] = "ip", ['p'] = "o", ['q'] = "w", ['r'] = "et",
        ['s'] = "ad", ['t'] = "ry", ['u'] = "yi", ['v'] = "cb", ['w'] = "qe", ['x'] = "zc", ['y'] = "tu", ['z'] = "x"
    };
}
