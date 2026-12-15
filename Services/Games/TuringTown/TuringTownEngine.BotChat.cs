using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

// How the bots chat in the discussion: each one's loop of waiting its turn, asking its agent (or sitting a quiet turn
// out), typing for as long as a person would and posting, paced to the humans and stopping before the end.
public sealed partial class TuringTownEngine
{
    private async Task BotChatLoopAsync(PlayerSeat bot, int round, CancellationToken ct)
    {
        try
        {
            int posted = 0;
            int attempt = 0;
            int quietTurns = 0;
            // How many chat lines there were when this bot last asked its agent (-1: it has not asked yet).
            long seen = -1;
            // Quiet turns do not use up the budget, so cap the attempts as well.
            while (attempt < _opt.BotMessagesPerRound * 3 && posted < _opt.BotMessagesPerRound)
            {
                // Keeping pace with the room: once this bot has said as much as the humans have, it waits for them
                // (unless someone is speaking to it).
                if (posted >= PaceBudget() && !HasWakeMention(bot))
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(Math.Max(250, _opt.BotChatMinDelayMs)), ct);
                    continue;
                }

                await WaitForTurnAsync(bot, ct);

                // Too close to the end to think of a line and type it. Like a person the timer catches mid-sentence, the
                // bot just shows as typing until the discussion ends, with no message and no call to the agent.
                if (DiscussionLeft() is { } left && left < LastLineCutoff(bot))
                {
                    await TypeUntilTheEndAsync(bot, left, ct);
                    break;
                }

                // Nothing said since this bot last asked, and nobody waiting on it: asking again would almost always come
                // back SKIP, and every ask is a paid model call. Like a person in a quiet chat it waits; after a couple of
                // quiet turns it asks anyway, so a lull can still be broken.
                bool nothingNew;
                lock (_gate)
                    nothingNew = _chatLines == seen && !_wake.Contains(bot.Id)
                                 && !(_pendingMentions.TryGetValue(bot.Id, out List<ChatLine>? waiting) && waiting.Count > 0);
                if (nothingNew && quietTurns < MaxQuietTurns)
                {
                    quietTurns++;
                    // A short wait of its own, so a game configured with no pause between turns does not spin here.
                    await _clock.Delay(TimeSpan.FromMilliseconds(250), ct);
                    continue;
                }
                quietTurns = 0;
                attempt++;

                ChatRequest request;
                lock (_gate)
                {
                    seen = _chatLines;
                    // Hand over what was said to the bot since it last spoke, and start collecting afresh.
                    ChatLine[] mentions = [];
                    if (_pendingMentions.TryGetValue(bot.Id, out List<ChatLine>? pending))
                    {
                        mentions = pending.ToArray();
                        pending.Clear();
                    }

                    // Aliases only. A bot is never told who is human and who is a bot.
                    BotContext context = BuildContext(bot, round);
                    request = new ChatRequest(bot.Alias, _room.ContentPolicy, round,
                        RecentLines(), mentions, context.AlivePlayers, context)
                    {
                        RoundNote = RoundNote(bot),
                        Mood = _moods.Describe(bot.Id)
                    };
                }

                string? line;
                string? error;
                bool typingShown = false;
                try
                {
                    DateTimeOffset asked = _clock.UtcNow;
                    line = await _agent.NextChatMessageAsync(request, ct);
                    NoteLatency(bot, _clock.UtcNow - asked);
                    if (line is null) continue;
                    line = PromptText.NormalizeDashes(line);

                    // "Typing" only once there is a line to type: shown while the model thinks, it was followed by nothing
                    // whenever the bot stayed quiet. The thinking time is already taken out of the pause before the turn
                    // (ShortenedBy). Near the end the typing is shortened so the line still lands before the timer.
                    await _broadcaster.Typing(_room, bot.Id, true);
                    typingShown = true;
                    TimeSpan typing = FitTyping(
                        TimeSpan.FromMilliseconds(TypingTargetMs(bot.Id, line.Length, _opt.BotTypingMsPerChar, _opt.BotTypingMaxMs, Random.Shared.NextDouble())),
                        DiscussionLeft(), TimeSpan.FromMilliseconds(_opt.BotEndMarginMs));
                    if (typing > TimeSpan.Zero) await _clock.Delay(typing, ct);

                    error = await PostChatAsync(bot, line, ct);
                }

                finally
                {
                    // Also when the discussion ends mid-typing. The client drops it when the message arrives too.
                    if (typingShown) await _broadcaster.Typing(_room, bot.Id, false);
                }

                if (error is null)
                {
                    posted++;
                    _moods.Spoke(bot.Id);
                    lock (_gate)
                    {
                        if (!_ownLines.TryGetValue(bot.Id, out List<string>? lines)) _ownLines[bot.Id] = lines = [];
                        lines.Add(line.Trim());
                        // Its own line is nothing new to it; anyone else's that came in meanwhile still is.
                        seen++;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The discussion ended.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot's chat failed", _room.Code);
        }
    }

    /// <summary>
    /// Shows the bot as typing for the rest of the discussion and sends nothing: the end-of-round look of someone still
    /// writing when the timer runs out. The indicator is cleared when the discussion ends.
    /// </summary>
    private async Task TypeUntilTheEndAsync(PlayerSeat bot, TimeSpan left, CancellationToken ct)
    {
        await _broadcaster.Typing(_room, bot.Id, true);
        try
        {
            await _clock.Delay(left, ct);
        }
        catch (OperationCanceledException)
        {
            // The discussion ended, as expected.
        }
        finally
        {
            await _broadcaster.Typing(_room, bot.Id, false);
        }
    }

    /// <summary>How long is left in the discussion, not counting a pause, or null outside a timed discussion.</summary>
    private TimeSpan? DiscussionLeft()
    {
        GameState s = _room.State;
        if (s.Stage != TuringTownStages.Discussion || s.EndsAtUtcMs is not { } end) return null;
        long now = s.PausedAtUtcMs ?? _clock.ToUnixMs(_clock.UtcNow);
        return TimeSpan.FromMilliseconds(Math.Max(0, end - now));
    }

    /// <summary>
    /// The typing time for a ready line, shortened so the line is posted at least <paramref name="margin"/> before the
    /// <paramref name="left"/> time runs out (down to no typing at all). Unchanged when there is no deadline.
    /// </summary>
    internal static TimeSpan FitTyping(TimeSpan typing, TimeSpan? left, TimeSpan margin) =>
        left is { } l ? TimeSpan.FromTicks(Math.Clamp((l - margin).Ticks, 0, Math.Max(0, typing.Ticks))) : typing;

    /// <summary>
    /// How long a bot "types" a line of <paramref name="length"/> characters: <paramref name="msPerChar"/> per character,
    /// scaled by a fixed per-bot speed and a little random variation, and never more than <paramref name="capMs"/>.
    /// </summary>
    internal static int TypingTargetMs(Guid botId, int length, int msPerChar, int capMs, double variation)
    {
        uint seed = BitConverter.ToUInt32(botId.ToByteArray(), 0);
        double speed = 0.85 + seed % 31 / 100.0;
        double jitter = 0.9 + Math.Clamp(variation, 0, 1) * 0.2;
        return (int)Math.Clamp(length * (double)msPerChar * speed * jitter, 0, Math.Max(0, capMs));
    }

    /// <summary>
    /// How many lines this bot may have said by now. Normally the per-round budget; with <see cref="TuringTownOptions.BotPaceToHumans"/>
    /// it follows the humans: about 1.3x what a living human has said this round, and at least one.
    /// </summary>
    private int PaceBudget()
    {
        if (_opt.BotPaceToHumans != true) return _opt.BotMessagesPerRound;

        lock (_gate)
        {
            IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
            HashSet<Guid> humans = seats.Where(s => !s.IsBot).Select(s => s.Id).ToHashSet();
            int living = Math.Max(1, seats.Count(s => !s.IsBot && s.Alive));
            int lines = _chat.Snapshot().Count(m => m.SentAtUtcMs >= _roundStartedMs && humans.Contains(m.PlayerId));
            return PacedBudget(lines, living, _opt.BotMessagesPerRound);
        }
    }

    /// <summary>
    /// The paced budget: about 1.3x the lines a living human has said this round, at least one, at most
    /// <paramref name="perRound"/>. The bot playground uses it too.
    /// </summary>
    internal static int PacedBudget(int humanLines, int livingHumans, int perRound) =>
        Math.Clamp((int)Math.Ceiling(humanLines / (double)Math.Max(1, livingHumans) * 1.3), 1, perRound);

    private bool HasWakeMention(PlayerSeat bot)
    {
        lock (_gate)
            return _wake.Contains(bot.Id);
    }

    /// <summary>Quiet turns in a row a bot waits out without asking its agent (see BotChatLoopAsync).</summary>
    internal const int MaxQuietTurns = 2;

    /// <summary>
    /// The least discussion time left for a bot to start a line: <see cref="TuringTownOptions.BotLastLineMs"/>, or longer
    /// when this bot's agent usually takes longer than that to answer (typing can shrink to nothing, the answer cannot), so
    /// it does not pay for a line that would arrive after the chat has closed.
    /// </summary>
    private TimeSpan LastLineCutoff(PlayerSeat bot)
    {
        double latency;
        lock (_gate)
            latency = _latencyMs.GetValueOrDefault(bot.Id);
        return TimeSpan.FromMilliseconds(Math.Max(_opt.BotLastLineMs, latency + _opt.BotEndMarginMs));
    }

    private void NoteLatency(PlayerSeat bot, TimeSpan took)
    {
        lock (_gate)
        {
            double ms = took.TotalMilliseconds;
            _latencyMs[bot.Id] = _latencyMs.TryGetValue(bot.Id, out double before) ? (before + ms) / 2 : ms;
        }
    }

    /// <summary>
    /// A pause shortened by how long this bot's agent usually takes to answer, so the line lands about when the
    /// pause says it should rather than that much later.
    /// </summary>
    private TimeSpan ShortenedBy(TimeSpan pause, PlayerSeat bot)
    {
        double ms;
        lock (_gate)
            ms = _latencyMs.GetValueOrDefault(bot.Id);

        TimeSpan result = pause - TimeSpan.FromMilliseconds(ms);
        return result < TimeSpan.Zero ? TimeSpan.Zero : result;
    }

    /// <summary>
    /// Waits for the bot's next turn: a random, human-like pause, or a shorter one if somebody @mentions it, so a
    /// bot that is spoken to usually answers soon after instead of ignoring the question.
    /// </summary>
    private async Task WaitForTurnAsync(PlayerSeat bot, CancellationToken ct)
    {
        TaskCompletionSource signal;
        bool alreadyMentioned;
        lock (_gate)
        {
            alreadyMentioned = _wake.Contains(bot.Id);
            signal = _mentionSignals[bot.Id] = GameClock.NewSignal();
        }

        if (!alreadyMentioned)
        {
            using CancellationTokenSource local = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task idle = _clock.Delay(ShortenedBy(GameClock.RandomDelay(_opt.BotChatMinDelayMs, _opt.BotChatMaxDelayMs, _random), bot), local.Token);

            Task first = await Task.WhenAny(idle, signal.Task);
            local.Cancel();
            ct.ThrowIfCancellationRequested();

            try
            {
                await idle;
            }
            catch (OperationCanceledException)
            {
                // We cancelled the idle wait ourselves because the bot was mentioned.
            }

            if (first == idle) return;
        }

        lock (_gate)
            _wake.Remove(bot.Id);

        // Someone spoke to this bot: reply after a short pause, like a person reading and typing.
        await _clock.Delay(ShortenedBy(GameClock.RandomDelay(_opt.BotMentionReplyMinDelayMs, _opt.BotMentionReplyMaxDelayMs, _random), bot), ct);
    }
}
