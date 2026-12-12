using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// The chat history of one game, capped at a limit, plus the per-player "slow down" rule. Thread-safe, and it
/// never calls out while holding its lock, so callers may use it from inside their own locks.
/// </summary>
internal sealed class ChatLog(int transcriptLimit, int minIntervalMs)
{
    private readonly object _lock = new();
    private readonly List<ChatMessage> _messages = [];
    private readonly Dictionary<Guid, DateTimeOffset> _lastPost = [];

    /// <summary>
    /// Records that <paramref name="playerId"/> is posting now. False (and nothing recorded) if they posted
    /// less than the minimum interval ago.
    /// </summary>
    public bool TryTakeTurn(Guid playerId, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_lastPost.TryGetValue(playerId, out DateTimeOffset last) && (now - last).TotalMilliseconds < minIntervalMs)
                return false;
            _lastPost[playerId] = now;
            return true;
        }
    }

    public void Add(ChatMessage message)
    {
        lock (_lock)
        {
            _messages.Add(message);
            if (_messages.Count > transcriptLimit) _messages.RemoveAt(0);
        }
    }

    public IReadOnlyList<ChatMessage> Snapshot()
    {
        lock (_lock)
            return _messages.ToArray();
    }

    public IReadOnlyList<ChatMessage> Recent(int count)
    {
        lock (_lock)
            return _messages.TakeLast(count).ToArray();
    }

    /// <summary>The last <paramref name="count"/> lines as a bot is shown them: who said what.</summary>
    public IReadOnlyList<ChatLine> RecentLines(int count) => Recent(count).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();

    /// <summary>
    /// Checks one line the same way in every game: a bot's waits out a pause and has its dashes evened out, then the
    /// line must pass <see cref="ChatFilter"/> and the room's content filter. Returns the cleaned line, or why it was
    /// refused.
    /// </summary>
    public static async Task<(string? Refused, string Cleaned)> CleanAsync(PlayerSeat sender, string? text, int maxLength,
        GameClock clock, IContentFilter contentFilter, ContentPolicy policy, CancellationToken ct)
    {
        if (sender.IsBot) await clock.WhenRunning(ct);
        if (sender.IsBot && text is not null) text = PromptText.NormalizeDashes(text);
        ChatCheck check = ChatFilter.Check(text, maxLength, out string cleaned);
        if (check != ChatCheck.Ok) return (ChatFilter.Describe(check), cleaned);
        if (!await contentFilter.IsAllowedAsync(cleaned, policy, ct)) return ("That message is not allowed.", cleaned);
        return (null, cleaned);
    }
}

/// <summary>
/// The chat's two actions, the same in every game that has a chat, because the client's chat (in core) sends them by
/// name. A game lists <see cref="Specs"/> with the stages its chat is open in.
/// </summary>
public static class ChatActions
{
    public const string Send = "chat.send";
    public const string Typing = "chat.typing";

    /// <summary>A chat line.</summary>
    public sealed record SendPayload(string? Text);

    /// <summary>Started (true) or stopped (false) typing in the chat box.</summary>
    public sealed record TypingPayload(bool Typing);

    public static GameActionSpec[] Specs(IReadOnlyList<string> stages) =>
    [
        new(Send, ActionAccess.Seat, stages, DuplicatePolicy.Handler, typeof(SendPayload)) { NotNow = "Chat is closed right now." },
        new(Typing, ActionAccess.Seat, stages, DuplicatePolicy.Replace, typeof(TypingPayload)) { NotNow = "Chat is closed right now." }
    ];
}
