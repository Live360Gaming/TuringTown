using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// Chat: a player's or a bot's line goes through the filters and the mention parser, then to the room; typing, and the
// transcript a refreshed client gets back.
public sealed partial class TuringTownEngine
{
    private async Task<string?> PostChatAsync(PlayerSeat sender, string? text, CancellationToken ct)
    {
        // A bot whose answer arrives during a pause holds it until the game resumes.
        if (sender.IsBot) await _clock.WhenRunning(ct);
        if (sender.IsBot && text is not null) text = PromptText.NormalizeDashes(text);
        ChatCheck check = ChatFilter.Check(text, _opt.ChatMaxLength, out string cleaned);
        if (check != ChatCheck.Ok) return ChatFilter.Describe(check);
        if (!await _contentFilter.IsAllowedAsync(cleaned, _room.ContentPolicy, ct)) return "That message is not allowed.";

        IReadOnlyList<PlayerSeat> mentioned =
            MentionParser.Find(cleaned, _room.GetSeats().Where(s => s.Id != sender.Id), _opt.MaxMentionsPerMessage);

        ChatMessage message;
        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Discussion) return "Chat is closed right now.";

            message = new ChatMessage(Guid.NewGuid(), sender.Id, sender.Alias, sender.Color, sender.CharacterId, cleaned,
                _clock.ToUnixMs(_clock.UtcNow), mentioned.Select(s => s.Id).ToArray());
            _chat.Add(message);
            if (_archive is not NullGameArchive)
                _archiveChat.Add(new ArchivedLine(sender.Alias, cleaned,
                    DateTimeOffset.FromUnixTimeMilliseconds(message.SentAtUtcMs), sender.IsBot, _room.State.Round));

            // A bot that was spoken to will answer, rather than waiting for its usual turn.
            foreach (PlayerSeat seat in mentioned.Where(s => s.IsBot))
            {
                if (!_pendingMentions.TryGetValue(seat.Id, out List<ChatLine>? pending))
                    _pendingMentions[seat.Id] = pending = [];
                pending.Add(new ChatLine(sender.Alias, cleaned));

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

    private IReadOnlyList<ChatLine> RecentLines() =>
        _chat.Recent(_opt.BotContextLines).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();

    public IReadOnlyList<ChatMessage> GetTranscript()
    {
        return _chat.Snapshot();
    }

    public async Task<string?> SendChatAsync(Guid playerId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!seat.Alive) return "You have been voted out. You can only watch now.";
        if (_room.State.Stage != TuringTownStages.Discussion) return "Chat is closed right now.";
        if (_clock.IsPaused) return "The game is paused.";

        if (!_chat.TryTakeTurn(playerId, _clock.UtcNow)) return "Slow down a little.";

        return await PostChatAsync(seat, text, _cts.Token);
    }

    /// <summary>A human started or stopped typing. Ignored unless they could send a message right now.</summary>
    public async Task SetTypingAsync(Guid playerId, bool typing)
    {
        if (!_room.TryGetSeat(playerId, out PlayerSeat seat) || seat.IsBot || !seat.Alive) return;
        if (_room.State.Stage != TuringTownStages.Discussion || (typing && _clock.IsPaused)) return;
        await _broadcaster.Typing(_room, playerId, typing);
    }
}
