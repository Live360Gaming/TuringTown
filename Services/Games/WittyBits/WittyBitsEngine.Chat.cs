using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

// The chat: open while everyone writes, votes and sees who wrote what (WittyBitsActions.ChatStages). Humans and bots
// post through the same filters, and the bots banter a little so they are never the only quiet ones in the room.
public sealed partial class WittyBitsEngine
{
    private readonly ChatLog _chat;

    // Guarded by _gate: how many lines humans have sent, and a signal that completes on the next one.
    private long _humanLines;
    private readonly StageSignal _humanSpoke = new();

    // A bot in its own matchup that says "mine" or "I wrote" gives itself away.
    private static readonly Regex ClaimsAnswer = new(@"\b(mine|my answer|my one|i wrote|wrote (it|that|this|one))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private bool ChatOpen => WittyBitsActions.ChatStages.Contains(_room.State.Stage);

    public IReadOnlyList<ChatMessage> GetTranscript() => _chat.Snapshot();

    /// <summary>A player says something in the chat.</summary>
    public async Task<string?> SendChatAsync(Guid playerId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!ChatOpen) return "Chat is closed right now.";
        if (_clock.IsPaused) return "The game is paused.";
        if (!_chat.TryTakeTurn(playerId, _clock.UtcNow)) return "Slow down a little.";

        return await PostChatAsync(seat, text, _cts.Token);
    }

    /// <summary>A player started or stopped typing. Ignored unless they could send a message right now.</summary>
    public async Task<string?> SetTypingAsync(Guid playerId, bool typing)
    {
        if (!_kit.TryGetHuman(playerId, out _)) return null;
        if (!ChatOpen || (typing && _clock.IsPaused)) return null;
        await _broadcaster.Typing(_room, playerId, typing);
        return null;
    }

    private async Task<string?> PostChatAsync(PlayerSeat sender, string? text, CancellationToken ct)
    {
        // A bot's line that arrives during a pause waits for the game to resume.
        (string? refused, string cleaned) = await ChatLog.CleanAsync(sender, text, _opt.ChatMaxLength, _clock, _contentFilter, _room.ContentPolicy, ct);
        if (refused is not null) return refused;

        ChatMessage message;
        lock (_gate)
        {
            if (!ChatOpen) return "Chat is closed right now.";
            message = new ChatMessage(Guid.NewGuid(), sender.Id, sender.Alias, sender.Color, sender.CharacterId, cleaned,
                _clock.ToUnixMs(_clock.UtcNow), [], _room.State.Round);
            _chat.Add(message);
            if (!sender.IsBot)
            {
                _humanLines++;
                _humanSpoke.Reset().TrySetResult();
            }
        }

        await _broadcaster.ChatMessage(_room, message);
        return null;
    }

    /// <summary>
    /// One bot's chat for one stage: maybe nothing, else a line after a while (sooner when a human speaks), and after
    /// that a line only in answer to a human, up to <see cref="WittyBitsOptions.BotChatLinesPerStage"/>. It shows as
    /// typing only once it has a line to type.
    /// </summary>
    private async Task BotChatAsync(PlayerSeat bot, WittyChatMoment moment, IReadOnlyList<string> prompts, IReadOnlyList<WittyEntry> answers,
        bool ownMatchup, CancellationToken ct)
    {
        try
        {
            if (_opt.BotChatLinesPerStage <= 0 || _random.Next(100) >= _opt.BotChatChancePercent) return;

            // At a matchup's result the screen is up for a few seconds: one quick reaction, or none.
            bool result = moment == WittyChatMoment.Result;
            int lines = result ? 1 : _opt.BotChatLinesPerStage;
            long heard = -1;
            for (int said = 0; said < lines; said++)
            {
                Task spoke;
                long humans;
                lock (_gate)
                {
                    spoke = _humanSpoke.Task;
                    humans = _humanLines;
                }

                if (said > 0 && humans == heard)
                {
                    // Nobody has answered its last line: it waits for a human rather than talk to itself.
                    await spoke.WaitAsync(ct);
                    await _clock.Delay(GameClock.RandomDelay(_opt.BotChatReplyMinDelayMs, _opt.BotChatReplyMaxDelayMs, _random), ct);
                }
                else
                {
                    using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Task wait = _clock.Delay(result
                        ? GameClock.RandomDelay(ResultReactMinMs, ResultReactMaxMs, _random)
                        : GameClock.RandomDelay(_opt.BotChatMinDelayMs, _opt.BotChatMaxDelayMs, _random), idle.Token);
                    if (await Task.WhenAny(wait, spoke) == wait) await wait;
                    else
                    {
                        idle.Cancel();
                        ct.ThrowIfCancellationRequested();
                        await _clock.Delay(GameClock.RandomDelay(_opt.BotChatReplyMinDelayMs, _opt.BotChatReplyMaxDelayMs, _random), ct);
                    }
                }

                (string Text, MoodEvent Outcome)? own = null;
                lock (_gate)
                {
                    heard = _humanLines;
                    if (result && _ownResults.TryGetValue(bot.Id, out var how)) own = how;
                }
                if (result && own is null) return;
                WittyChatRequest request = new(new BotKey(_gameId, bot.Id), bot.Alias, moment, prompts, answers, ownMatchup,
                    RecentLines(), _opt.ChatMaxLength, _room.ContentPolicy, _night?.Snapshot())
                {
                    Mood = _moods.Describe(bot.Id),
                    Result = own?.Text ?? "",
                    Outcome = own?.Outcome
                };
                string? line = await _agent.ChatAsync(request, ct);
                if (string.IsNullOrWhiteSpace(line) || GivesAwayAnswer(bot.Id, line, moment, ownMatchup)) continue;
                line = Typed(line, bot.Id, _opt.BotChatTypoPercent, _opt.ChatMaxLength);

                // Nobody can type while the game is paused, so a name that starts to would be a bot's.
                await _clock.WhenRunning(ct);
                bool typingShown = false;
                try
                {
                    await _broadcaster.Typing(_room, bot.Id, true);
                    typingShown = true;
                    int typingMs = Math.Min(_opt.BotTypingMaxMs, line.Length * _opt.BotTypingMsPerChar);
                    await _clock.Delay(TimeSpan.FromMilliseconds(typingMs * (0.7 + 0.6 * _random.NextDouble())), ct);
                    string? error = await PostChatAsync(bot, line, ct);
                    if (error is null) _moods.Spoke(bot.Id);
                    if (error is not null) _logger.LogDebug("Room {Room}: a bot's Witty Bits chat line was refused: {Error}", _room.Code, error);
                }
                finally
                {
                    // Also when the stage ends mid-typing. Clients drop the flag when the message arrives too.
                    if (typingShown) await _broadcaster.Typing(_room, bot.Id, false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The stage is over.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot's Witty Bits chat failed", _room.Code);
        }
    }

    // How soon a bot reacts once a matchup's result shows: the screen is up for MatchupResultSeconds only.
    private const int ResultReactMinMs = 400;
    private const int ResultReactMaxMs = 1200;

    /// <summary>True when a bot's line would give its own answer away: the answer itself, or "mine" in its own matchup.</summary>
    private bool GivesAwayAnswer(Guid botId, string line, WittyChatMoment moment, bool ownMatchup)
    {
        string said = Normalize(line);
        string[] own;
        lock (_gate)
            own = _answers.Where(a => a.Key.PlayerId == botId).Select(a => a.Value)
                .Concat(_plainAnswers.Where(a => a.Key.PlayerId == botId).Select(a => a.Value)).Select(Normalize).Where(a => a.Length >= 4).ToArray();
        if (own.Any(answer => said.Contains(answer, StringComparison.Ordinal) || (said.Length >= 12 && answer.Contains(said, StringComparison.Ordinal))))
            return true;
        return moment == WittyChatMoment.Matchup && ownMatchup && ClaimsAnswer.IsMatch(line);
    }

    private static string Normalize(string text) =>
        string.Join(' ', new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private IReadOnlyList<ChatLine> RecentLines() => _chat.RecentLines(_opt.BotChatContextLines);
}
