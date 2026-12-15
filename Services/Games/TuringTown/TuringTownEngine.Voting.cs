using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// Voting: the Voting and Reveal stages, the suspicion meter, casting a vote, and counting the votes to decide who, if
// anyone, is voted out.
public sealed partial class TuringTownEngine
{
    /// <summary>
    /// Adds this round's votes to the meter. Only the final round eliminates: the player with the most votes, with a tie
    /// settled by who was more suspected in the earlier rounds. Still tied, or no votes, eliminates nobody.
    /// Also says whether the round's top suspect is a bot (null when there is none), for the points only.
    /// </summary>
    private (RevealData Reveal, bool? SuspectIsBot, Guid? Suspect) TallyVotes(bool final)
    {
        lock (_gate)
        {
            Dictionary<Guid, PlayerSeat> seats = _room.GetSeats().ToDictionary(s => s.Id);
            VoteTally.Result result = VoteTally.Plurality(_votes.Values, id => seats.TryGetValue(id, out PlayerSeat seat) && seat.Alive);

            VoteCount[] tally = result.Counts
                .Select(kv => new VoteCount(seats[kv.Key].Alias, kv.Value))
                .OrderByDescending(v => v.Votes)
                .ThenBy(v => v.Alias, StringComparer.Ordinal)
                .ToArray();

            Guid? suspect = result.Winner;
            if (final && suspect is null && result.Counts.Count > 0)
            {
                int top = result.Counts.Max(kv => kv.Value);
                Guid[] tied = result.Counts.Where(kv => kv.Value == top).Select(kv => kv.Key).ToArray();
                int most = tied.Max(id => _suspicion.GetValueOrDefault(id));
                Guid[] mostSuspected = tied.Where(id => _suspicion.GetValueOrDefault(id) == most).ToArray();
                if (mostSuspected.Length == 1) suspect = mostSuspected[0];
            }

            foreach (KeyValuePair<Guid, int> count in result.Counts)
                _suspicion[count.Key] = _suspicion.GetValueOrDefault(count.Key) + count.Value;

            bool? suspectIsBot = suspect is { } top1 ? seats[top1].IsBot : null;
            if (final && suspect is { } caught)
            {
                PlayerSeat eliminated = seats[caught];
                _room.Eliminate(eliminated.Id);
                return (new RevealData(eliminated.ToInfo() with { Alive = false }, eliminated.IsBot, tally, true, Meter()), suspectIsBot, suspect);
            }

            return (new RevealData(null, null, tally, final, Meter()), suspectIsBot, suspect);
        }
    }

    private async Task<Side?> RunVotingAndRevealAsync(int round, bool final)
    {
        TimeSpan duration = TimeSpan.FromSeconds(_opt.VotingSeconds);
        lock (_gate)
        {
            _votes.Clear();
            _stageDone.Reset();
        }

        await EnterStageAsync(TuringTownStages.Voting, round, 0, duration, VotingData());
        await UpdateProgressAsync();

        await _clock.RunStageAsync(duration, _stageDone.Task, ct => BotSeats().Select(b => BotVoteAsync(b, round, ct)));

        // Before the tally, so nobody's screen shows who is out while the announcer is still talking.
        if (final) await TransitionAsync(ShowBeats.Verdict, round);

        (RevealData reveal, bool? suspectIsBot, Guid? suspect) = TallyVotes(final);
        if (!final)
        {
            lock (_gate)
                reveal = reveal with { HostLine = HostLine(ShowBeats.Meter) };
        }
        RecordRound(round, reveal);

        // Each round is worth double the one before, so the final vote matters most. Nobody is told who gained.
        if (suspectIsBot is { } caughtBot)
        {
            int value = _opt.RoundPoints << Math.Min(round - 1, 20);
            if (caughtBot) _humanPoints += value;
            else _aiPoints += value;
        }

        // The Saboteur earns the AI points for topping the first vote, and more for being voted out at the end. Nobody is
        // told until the night's Finale.
        if (suspect is { } top && _room.TryGetSeat(top, out PlayerSeat topSeat) && topSeat.IsSaboteur)
        {
            lock (_gate)
                _saboteurPoints += final ? _opt.SaboteurEliminatedPoints : _opt.SaboteurSuspectPoints;
        }

        // Tell everyone who is out before the reveal, so the voted-out player's own screen switches to watching.
        await _broadcaster.RosterChanged(_room);

        // From here on the bot is public knowledge, announced by the Reveal state itself: the room publishes it with
        // that state, in one step (a join while the reveal waits on a pause must not see it early).
        Guid[] unmask = reveal is { WasBot: true, Eliminated: { } found } ? [found.Id] : [];
        TimeSpan revealTime = TimeSpan.FromSeconds(_opt.RevealSeconds);
        await EnterStageAsync(TuringTownStages.Reveal, round, 0, revealTime, reveal, unmask);
        lock (_gate)
            _unmasked.UnionWith(unmask);
        await _clock.WaitAsync(revealTime);

        // The Final vote is the decision: the humans win only if it caught a bot.
        return final ? reveal.WasBot == true ? Side.Humans : Side.Ai : null;
    }

    // ---------------------------------------------------------------- the meter

    /// <param name="beat">The beat whose line is said over this screen, so its AI host line can show with it.</param>
    private RoundData CurrentRoundData(string? beat = null)
    {
        lock (_gate)
        {
            bool rapid = _roundKind == RoundKind.RapidFire;
            bool hotSeat = _roundKind == RoundKind.HotSeat;
            // Topic answers are never in here: only the one drawn, once the draw is made.
            PlayerInfo? hot = hotSeat && _hotSeat is { } id && _room.TryGetSeat(id, out PlayerSeat seat) ? seat.ToInfo() : null;
            return new RoundData(_roundKind, Meter())
            {
                HotSeat = hot,
                Questions = rapid ? _sheet.Questions : null,
                Topic = hotSeat ? _topic : null,
                ShownAnswer = hot is null ? null : _shownAnswer,
                HostLine = beat is null ? null : HostLine(beat)
            };
        }
    }

    private RoundData VotingData()
    {
        RoundData data = CurrentRoundData(_roundKind switch
        {
            RoundKind.RapidFire => ShowBeats.Tap,
            RoundKind.Final => ShowBeats.Final,
            _ => null
        });
        lock (_gate)
            return _roundKind == RoundKind.RapidFire ? data with { Answers = PublicRapidAnswers() } : data;
    }

    /// <summary>Everyone's share of the suspicion votes so far, most suspected first. Call with the gate held.</summary>
    private SuspicionLevel[] Meter()
    {
        int total = _suspicion.Values.Sum();
        return _room.GetSeats()
            .Select(s =>
            {
                int votes = _suspicion.GetValueOrDefault(s.Id);
                return new SuspicionLevel(s.Id, s.Alias, votes, total == 0 ? 0 : (int)Math.Round(votes * 100.0 / total));
            })
            .OrderByDescending(l => l.Votes)
            .ThenBy(l => l.Alias, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// How the vote the room just saw leaves each player: the one the meter points at feels it, and a vote decided by one
    /// vote leaves everyone wired. Public results only, for every seat alike (a mood is only ever read for a bot). Call
    /// with the gate held.
    /// </summary>
    private void FeelTheVote(RevealData reveal)
    {
        int[] top = reveal.Tally.Select(t => t.Votes).OrderDescending().Take(2).ToArray();
        bool close = top.Length == 2 && top[0] > 0 && top[0] - top[1] <= 1;
        SuspicionLevel[] meter = reveal.Meter.ToArray();
        Guid? suspected = meter.Length > 0 && meter[0].Votes > 0 && (meter.Length == 1 || meter[0].Votes > meter[1].Votes)
            ? meter[0].PlayerId
            : null;
        foreach (PlayerSeat seat in _room.GetSeats().Where(s => s.Alive))
        {
            if (close) _moods.Feel(seat.Id, MoodEvent.CloseVote);
            if (seat.Id == suspected) _moods.Feel(seat.Id, MoodEvent.Suspected);
        }
    }

    /// <summary>
    /// Remembers what the Reveal showed (public information only), then lets each living bot condense its notes in
    /// the background, so the Reveal is never held up.
    /// </summary>
    private void RecordRound(int round, RevealData reveal)
    {
        IReadOnlyList<ChatLine> transcript;
        lock (_gate)
        {
            _history.Add(new RoundOutcome(round, reveal.Eliminated?.Alias, reveal.WasBot, reveal.Tally));
            FeelTheVote(reveal);
            // The whole room saw the reveal, so the AI team may remember it for the rest of the night.
            _night?.AddHighlight(reveal.Eliminated is { } gone
                ? $"Turing Town final vote: {gone.Alias} was voted out and was {(reveal.WasBot == true ? "an AI" : "a human")}."
                : reveal.Final
                    ? "Turing Town final vote: nobody was voted out."
                    : $"Turing Town round {round}: nobody was voted out, the votes only moved the suspicion meter.");
            long since = _roundStartedMs;
            transcript = _roundKind == RoundKind.RapidFire
                ? RapidLines()
                : _chat.Snapshot().Where(m => m.SentAtUtcMs >= since).Select(m => new ChatLine(m.Alias, m.Text)).ToArray();
        }

        // Notes only help a bot in a later round. After the final vote the game ends and its memory is deleted, so writing
        // them would be a model call per bot that nobody reads.
        if (reveal.Final) return;

        foreach (PlayerSeat bot in BotSeats())
        {
            BotContext context;
            CancellationToken token;
            lock (_gate)
            {
                context = BuildContext(bot, round);
                _roundNotesStop ??= CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                token = _roundNotesStop.Token;
            }

            Task note = Task.Run(async () =>
            {
                try
                {
                    await _agent.EndRoundAsync(new RoundEndRequest(context, _room.ContentPolicy, transcript), token);
                }
                catch (OperationCanceledException)
                {
                    // The game ended.
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Room {Room}: a bot could not write its round notes", _room.Code);
                }
            });
            lock (_gate) _roundNotes.Add(note);
        }
    }

    public async Task<string?> CastVoteAsync(Guid playerId, Guid targetId)
    {
        if (!_kit.TryGetHuman(playerId, out PlayerSeat seat)) return EngineKit.UnknownPlayer;
        if (!seat.Alive) return "You have been voted out. You can only watch now.";
        if (_clock.IsPaused) return "The game is paused.";

        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Voting) return "Voting is closed.";
            if (targetId == playerId || !_room.TryGetSeat(targetId, out PlayerSeat target) || !target.Alive)
                return "Pick another player who is still in.";
            _votes[playerId] = targetId;
        }

        await UpdateProgressAsync();
        return null;
    }
}
