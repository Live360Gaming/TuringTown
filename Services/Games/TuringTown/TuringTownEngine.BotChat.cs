using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

// How the bots chat in the Lineup: each one's loop of waiting its turn, asking its agent (or sitting a quiet turn
// out), typing for as long as a person would and posting, paced to the humans and stopping before the end.
public sealed partial class TuringTownEngine
{
    // Guarded by _gate: how long each bot's agent usually takes to answer.
    private readonly Dictionary<Guid, double> _latencyMs = [];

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
                if (posted >= PaceBudget(bot.Id, round) && !HasWakeMention(bot))
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(Math.Max(250, _opt.BotChatMinDelayMs)), ct);
                    continue;
                }

                await WaitForTurnAsync(bot, ct);

                // Too close to the end to think of a line and type it: this bot is done. It shows nothing, since every bot
                // "typing" to the bell without a message was a tell.
                if (ChatLeft() is { } left && left < LastLineCutoff(bot)) break;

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

                    // Aliases only. A bot is never told who is human and who is a bot, nor who wrote any card but its own.
                    request = new ChatRequest(_room.ContentPolicy, _prompt, _cards.Select(c => new LineupCard(c.Id, c.Text)).ToArray(),
                        _cards.First(c => c.Author == bot.Id).Id, RecentLines(), mentions, BuildContext(bot, round))
                    {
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
                    line = BotTyping.Type(PromptText.NormalizeDashes(line), request.Context.Key, request.Context.Style,
                        _opt.BotChatTypoPercent, _opt.ChatMaxLength, _random, Aliases());

                    // Nobody can type while the game is paused, so a name that starts to would be a bot's.
                    await _clock.WhenRunning(ct);

                    // "Typing" only once there is a line to type: shown while the model thinks, it was followed by nothing
                    // whenever the bot stayed quiet. The thinking time is already taken out of the pause before the turn
                    // (ShortenedBy). Near the end the typing is shortened so the line still lands before the timer.
                    await _broadcaster.Typing(_room, bot.Id, true);
                    typingShown = true;
                    TimeSpan typing = FitTyping(
                        TimeSpan.FromMilliseconds(TypingTargetMs(bot.Id, line.Length, _opt.BotTypingMsPerChar, _opt.BotTypingMaxMs, Random.Shared.NextDouble())),
                        ChatLeft(), TimeSpan.FromMilliseconds(_opt.BotEndMarginMs));
                    if (typing > TimeSpan.Zero) await _clock.Delay(typing, ct);

                    error = await PostChatAsync(bot, line, ct);
                }

                finally
                {
                    // Also when the Lineup ends mid-typing. The client drops it when the message arrives too.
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
            // The Lineup ended.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: a bot's chat failed", _room.Code);
        }
    }

    /// <summary>How long is left in the Lineup, not counting a pause, or null outside one.</summary>
    private TimeSpan? ChatLeft() => TimeLeft(TuringTownStages.Lineup);

    /// <summary>How long is left in <paramref name="stage"/>, not counting a pause, or null when it is not running.</summary>
    private TimeSpan? TimeLeft(string stage)
    {
        GameState s = _room.State;
        if (s.Stage != stage || s.EndsAtUtcMs is not { } end) return null;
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
    /// it follows the humans: about 1.3x what one of them has said this round, so nothing while they are all silent.
    /// </summary>
    private int PaceBudget(Guid bot, int round)
    {
        if (_opt.BotPaceToHumans != true) return _opt.BotMessagesPerRound;

        lock (_gate)
        {
            HashSet<Guid> humans = _room.GetSeats().Where(s => !s.IsBot).Select(s => s.Id).ToHashSet();
            int lines = _chat.Snapshot().Count(m => m.SentAtUtcMs >= _chatOpenedMs && humans.Contains(m.PlayerId));
            if (_paceRound != round)
            {
                _paceRound = round;
                _paceOrder = _random.Shuffled(_cards.Where(c => c.WasAi).Select(c => c.Author));
            }
            return PacedBudget(lines, humans.Count, _opt.BotMessagesPerRound, Array.IndexOf(_paceOrder, bot), _paceOrder.Length);
        }
    }

    // Guarded by _gate: the bots with a card in the order they join this round's chat, drawn anew every round.
    private Guid[] _paceOrder = [];
    private int _paceRound;

    /// <summary>
    /// The paced budget: about 1.3x the lines a human has said this round, none while no human has typed (a
    /// room talking aloud would know whoever types is the bot), at most
    /// <paramref name="perRound"/>. The first bot (<paramref name="place"/> 0 of <paramref name="bots"/>) may answer the first
    /// line; each later one needs some more, so that they do not all speak up right after the same line. The bot playground
    /// uses it too.
    /// </summary>
    internal static int PacedBudget(int humanLines, int humans, int perRound, int place = 0, int bots = 1)
    {
        if (humanLines <= 0) return 0;
        double share = humanLines / (double)Math.Max(1, humans) * 1.3;
        double behind = Math.Max(0, place) / (double)Math.Max(1, bots);
        return Math.Clamp((int)Math.Ceiling(share - behind), 0, perRound);
    }

    private bool HasWakeMention(PlayerSeat bot)
    {
        lock (_gate)
            return _wake.Contains(bot.Id);
    }

    /// <summary>Quiet turns in a row a bot waits out without asking its agent (see BotChatLoopAsync).</summary>
    internal const int MaxQuietTurns = 2;

    /// <summary>
    /// The least time left for a bot to start a line: <see cref="TuringTownOptions.BotLastLineMs"/>, or longer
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
