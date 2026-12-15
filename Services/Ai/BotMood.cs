using System.Text.RegularExpressions;

namespace TuringTown.Services.Ai;

/// <summary>Something a bot saw happen that colours how it talks for a little while. Public events only.</summary>
public enum MoodEvent
{
    /// <summary>A line that mentions the bot sounds like an accusation.</summary>
    Accused,
    /// <summary>The bot was drawn for the hot seat.</summary>
    HotSeat,
    /// <summary>The suspicion vote that just ended put the bot at the top of the meter.</summary>
    Suspected,
    /// <summary>The vote that just ended was decided by one vote or less.</summary>
    CloseVote,
    /// <summary>Witty Bits: every vote went to the bot's answer.</summary>
    AnswerSwept,
    /// <summary>Witty Bits: the bot's answer won its matchup.</summary>
    AnswerWon,
    /// <summary>Witty Bits: the bot's answer lost its matchup.</summary>
    AnswerLost,
    /// <summary>Witty Bits: the bot's answer got no votes at all.</summary>
    AnswerShutOut,
}

/// <summary>
/// The bots' moods, moved by what happens in the game instead of drawn at random: an accusation stings, the hot seat
/// rattles, a won matchup pleases. A mood fades after <see cref="Lasts"/> or after the bot has spoken
/// <see cref="LinesItLasts"/> lines; a stronger event replaces a weaker one. It holds aliases of nobody and never a role:
/// only the event, as the whole room saw it. Thread safe: chat, votes and bot turns run on different tasks.
/// </summary>
public sealed partial class BotMoods(Func<DateTimeOffset> now)
{
    /// <summary>How long a mood lasts if the bot says nothing.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromSeconds(90);

    /// <summary>How many lines a mood colours before it fades.</summary>
    public const int LinesItLasts = 2;

    private sealed record Feeling(string Word, string Reason, int Strength, DateTimeOffset Until, int LinesLeft);

    // How a human player would feel at each event (a bot playing human feels the same: being caught out is news to it
    // too). Words a human would use for themselves; BotOutputGuard strips any of them used as a label ("salty: ...").
    private static readonly Dictionary<MoodEvent, (string Word, string Reason, int Strength)> Table = new()
    {
        [MoodEvent.Accused] = ("prickly", "someone just called you out in the chat", 3),
        [MoodEvent.HotSeat] = ("rattled", "you are on the hot seat and everyone is reading the answer under your name", 4),
        [MoodEvent.Suspected] = ("defensive", "the suspicion meter now points at you more than anyone", 3),
        [MoodEvent.CloseVote] = ("wired", "the last vote came down to a single vote", 1),
        [MoodEvent.AnswerSwept] = ("gloating", "every single vote went to your answer", 4),
        [MoodEvent.AnswerWon] = ("pleased", "your answer just won its matchup", 3),
        [MoodEvent.AnswerLost] = ("salty", "your answer just lost its matchup", 3),
        [MoodEvent.AnswerShutOut] = ("indignant", "your answer did not get a single vote", 4),
    };

    /// <summary>Every mood word, for the guard's label list.</summary>
    public static IEnumerable<string> Words => Table.Values.Select(v => v.Word);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Feeling> _feelings = [];

    /// <summary>The bot saw <paramref name="what"/> happen. Replaces its mood unless the current one is stronger.</summary>
    public void Feel(Guid bot, MoodEvent what)
    {
        (string word, string reason, int strength) = Table[what];
        DateTimeOffset at = now();
        lock (_gate)
        {
            if (_feelings.TryGetValue(bot, out Feeling? current) && current.Until > at && current.Strength > strength) return;
            _feelings[bot] = new Feeling(word, reason, strength, at + Lasts, LinesItLasts);
        }
    }

    /// <summary>The bot's mood as a prompt sentence ("Mood for this line: prickly, because ..."), or null when it has none.</summary>
    public string? Describe(Guid bot)
    {
        lock (_gate)
        {
            if (!_feelings.TryGetValue(bot, out Feeling? f)) return null;
            if (f.Until > now()) return $"Mood for this line: {f.Word}, because {f.Reason}.";
            _feelings.Remove(bot);
            return null;
        }
    }

    /// <summary>The bot sent a line: its mood has one line less to go.</summary>
    public void Spoke(Guid bot)
    {
        lock (_gate)
        {
            if (!_feelings.TryGetValue(bot, out Feeling? f)) return;
            if (f.LinesLeft <= 1) _feelings.Remove(bot);
            else _feelings[bot] = f with { LinesLeft = f.LinesLeft - 1 };
        }
    }

    /// <summary>Whether a line sounds like an accusation (suspicion words), for a line that mentions someone.</summary>
    public static bool IsAccusation(string text) => Accusing.IsMatch(text);

    [GeneratedRegex(@"\b(bot|bots|ai|robot|sus|suspicious|lying|liar|fake|sketchy|vote|voting|trust|weird|scripted)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Accusing { get; }
}
