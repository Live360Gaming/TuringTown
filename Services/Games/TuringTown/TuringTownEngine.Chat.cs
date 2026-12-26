using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// Chat: a player's or a bot's line goes through the filters and the mention parser, then to the room; typing, and the
// transcript a refreshed client gets back.
public sealed partial class TuringTownEngine
{
    private const string ChatClosed = "Chat is closed right now.";

    // Guarded by _gate.
    private readonly List<ArchivedLine> _archiveChat = [];
    private long _chatOpenedMs;
    private bool _chatOpen;

    // Lines that @mentioned a bot and that it has not answered yet, and a signal that wakes the bot when one arrives.
    private readonly Dictionary<Guid, List<ChatLine>> _pendingMentions = [];
    private readonly Dictionary<Guid, TaskCompletionSource> _mentionSignals = [];

    // Bots that were mentioned and should answer soon (a mention the bot "ignores" stays in _pendingMentions only).
    private readonly HashSet<Guid> _wake = [];

    // Every chat line posted this game. The log itself is capped, so its length cannot tell a bot whether anything new was
    // said; this count can.
    private long _chatLines;

    /// <summary>Sets whether the Lineup about to start has a chat. Call with the gate held.</summary>
    private void OpenChat(bool open)
    {
        // Mentions from an earlier round are old news.
        _pendingMentions.Clear();
        _mentionSignals.Clear();
        _wake.Clear();
        _moods.Forget(MoodEvent.Accused);
        _chatOpen = open;
        _chatOpenedMs = _clock.ToUnixMs(_clock.UtcNow);
    }

    private bool ChatIsOpen()
    {
        lock (_gate)
            return _chatOpen && _room.State.Stage == TuringTownStages.Lineup;
    }

    private async Task<string?> PostChatAsync(PlayerSeat sender, string? text, CancellationToken ct)
    {
        // A bot whose answer arrives during a pause holds it until the game resumes.
        (string? refused, string cleaned) = await ChatLog.CleanAsync(sender, text, _opt.ChatMaxLength, _clock, _contentFilter, _room.ContentPolicy, ct);
        if (refused is not null) return refused;

        IReadOnlyList<PlayerSeat> mentioned =
            MentionParser.Find(cleaned, _room.GetSeats().Where(s => s.Id != sender.Id), _opt.MaxMentionsPerMessage);

        ChatMessage message;
        lock (_gate)
        {
            if (!ChatIsOpen()) return ChatClosed;

            message = new ChatMessage(Guid.NewGuid(), sender.Id, sender.Alias, sender.Color, sender.CharacterId, cleaned,
                _clock.ToUnixMs(_clock.UtcNow), mentioned.Select(s => s.Id).ToArray(), _room.State.Round);
            _chat.Add(message);
            _chatLines++;
            if (_archive is not NullGameArchive)
                _archiveChat.Add(new ArchivedLine(sender.Alias, cleaned,
                    DateTimeOffset.FromUnixTimeMilliseconds(message.SentAtUtcMs), sender.IsBot, _room.State.Round));

            // A bot that was spoken to will answer, rather than waiting for its usual turn.
            foreach (PlayerSeat seat in mentioned.Where(s => s.IsBot))
            {
                if (!_pendingMentions.TryGetValue(seat.Id, out List<ChatLine>? pending))
                    _pendingMentions[seat.Id] = pending = [];
                pending.Add(new ChatLine(sender.Alias, cleaned));
                if (BotMoods.IsAccusation(cleaned)) _moods.Feel(seat.Id, MoodEvent.Accused);

                // Not every question gets an instant answer: now and then the bot only gets to it on its next normal
                // turn (the line stays pending and is handed over then).
                if (_random.Next(100) < _opt.BotMentionIgnorePercent) continue;

                _wake.Add(seat.Id);
                if (_mentionSignals.TryGetValue(seat.Id, out TaskCompletionSource? signal)) signal.TrySetResult();
            }
        }

        await _broadcaster.ChatMessage(_room, message);
        return null;
    }

    /// <summary>
    /// The latest lines of this round's chat, as a bot is shown them. Never an earlier round's: the cards have new numbers
    /// now, so an old "3 is so fake" would be about the wrong card. Call with the gate held.
    /// </summary>
    private IReadOnlyList<ChatLine> RecentLines()
    {
        int round = _room.State.Round;
        return _chat.Snapshot().Where(m => m.Round == round).TakeLast(_opt.BotContextLines).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();
    }

    public IReadOnlyList<ChatMessage> GetTranscript()
    {
        return _chat.Snapshot();
    }

    public async Task<string?> SendChatAsync(Guid playerId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!ChatIsOpen()) return ChatClosed;
        if (_clock.IsPaused) return "The game is paused.";

        if (!_chat.TryTakeTurn(playerId, _clock.UtcNow)) return "Slow down a little.";

        return await PostChatAsync(seat, text, _cts.Token);
    }

    /// <summary>A human started or stopped typing. Ignored unless they could send a message right now.</summary>
    public async Task SetTypingAsync(Guid playerId, bool typing)
    {
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot) return;
        if (!ChatIsOpen() || (typing && _clock.IsPaused)) return;
        await _broadcaster.Typing(_room, playerId, typing);
    }
}
