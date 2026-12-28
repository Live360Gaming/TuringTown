using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// A round: everyone writes, the cards are shuffled and dealt, everyone picks, the cards are turned over. And the Results.
public sealed partial class TuringTownEngine
{
    /// <summary>A card and its author. Never sent anywhere before Results.</summary>
    private sealed record Card(string Id, Guid Author, string Text, bool WasAi);

    private sealed record PlayedRound(int Round, string Prompt, IReadOnlyList<Card> Cards, CardScoring.Score Score, int Players);

    // All guarded by _gate, except _usedPrompts, which only the game loop touches.
    private readonly HashSet<string> _usedPrompts = [];
    private readonly StageSignal _stageDone = new();

    // Writing: half of the humans have answered (the bots may start), and all of them have.
    private readonly StageSignal _halfWritten = new();
    private readonly StageSignal _allWritten = new();
    private readonly Dictionary<Guid, string> _answers = [];
    private bool _writing;
    private string _prompt = "";

    private Card[] _cards = [];

    // What each human has marked, and how long those who locked in took. Marks that were never locked in still count when
    // the time runs out, at the least they can pay.
    private readonly Dictionary<Guid, string[]> _picks = [];
    private readonly Dictionary<Guid, int> _lockedMs = [];
    private readonly HashSet<Guid> _botsPicked = [];
    private bool _picking;

    // How many of each round's cards are an AI's (one or two). Never sent, and never written to a log during the game.
    private readonly int[] _aiCards;

    private readonly List<PlayedRound> _played = [];
    private readonly SeatPoints _points = new();
    private int _aiPoints;

    // How often each author's cards have been picked, for the last round's tie and the Finale.
    private readonly SeatPoints _suspicion = new();

    // What the night's Saboteur (a human playing for the AI, PlayerSeat.IsSaboteur) earned the AI with cards that drew the
    // most picks. The first of them pays once a game.
    private int _saboteurPoints;
    private bool _saboteurSuspected;

    /// <summary>The points so far, for tests: per seat, the AI team's, and what the Saboteur earned it.</summary>
    internal (IReadOnlyDictionary<Guid, int> Seats, int Ai, int Saboteur) Points
    {
        get
        {
            lock (_gate)
                return (_points.ToDictionary(), _aiPoints, _saboteurPoints);
        }
    }

    /// <summary>
    /// The bots that have a card this round: one or two of them (see <see cref="PlanAiCards"/>), taking turns when it is one.
    /// A bot with no card looks like any other seat: it counts as done with the others.
    /// </summary>
    private PlayerSeat[] WritingBots(int round)
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        PlayerSeat[] bots = seats.Where(s => s.IsBot).OrderBy(s => s.Id).ToArray();
        int writing = Math.Min(bots.Length, _aiCards[Math.Clamp(round, 1, _aiCards.Length) - 1]);
        return Enumerable.Range(0, writing).Select(i => bots[(round - 1 + i) % bots.Length]).ToArray();
    }

    /// <summary>
    /// How many AI's cards each round has, at random. A game has rounds with one and rounds with two, so that neither can be
    /// taken for granted, unless <paramref name="twoPercent"/> is 0 or 100.
    /// </summary>
    internal static int[] PlanAiCards(int rounds, int twoPercent, IRandomSource random)
    {
        int[] plan = Enumerable.Range(0, Math.Max(1, rounds)).Select(_ => random.NextDouble() * 100 < twoPercent ? 2 : 1).ToArray();
        if (twoPercent is > 0 and < 100 && plan.Length > 1 && plan.Distinct().Count() == 1)
            plan[random.Next(0, plan.Length)] = plan[0] == 1 ? 2 : 1;
        return plan;
    }

    // ---------------------------------------------------------------- writing

    private async Task RunWritingAsync(int round, string prompt, bool skipped)
    {
        TimeSpan duration = TimeSpan.FromSeconds(_opt.WritingSeconds);
        lock (_gate)
        {
            _prompt = prompt;
            _answers.Clear();
            _writing = true;
            _stageDone.Reset();
            _halfWritten.Reset();
            _allWritten.Reset();
        }

        await _stages.EnterAsync(TuringTownStages.Writing, round, 0, duration, new TownWritingData(round, _opt.Rounds, prompt, _opt.ValueOf(round), skipped));
        await UpdateProgressAsync();
        await _clock.RunStageAsync(duration, _stageDone.Task, ct => WritingBots(round).Select(bot => BotWriteAsync(bot, round, duration, ct)));

        // The humans are done; a bot whose card is missing, or that a human's later answer now matches, gets a scripted one.
        lock (_gate)
        {
            _writing = false;
            foreach (string answer in HumanAnswers()) _humanTexts.Add(answer);
        }
        await FillInBotCardsAsync(prompt, round);
    }

    /// <summary>A player writes (or rewrites) their answer to the round's prompt.</summary>
    public async Task<string?> SubmitAnswerAsync(Guid playerId, string? text)
    {
        if (!_kit.TryGetHuman(playerId, out _)) return EngineKit.UnknownPlayer;
        if (_room.State.Stage != TuringTownStages.Writing) return "Writing time is over.";
        if (_clock.IsPaused) return "The game is paused.";

        string prompt;
        lock (_gate)
            prompt = _prompt;

        ChatCheck check = ChatFilter.Check(text, _opt.AnswerMaxLength, out string clean);
        if (check != ChatCheck.Ok) return check == ChatCheck.TooLong ? "That answer is too long." : ChatFilter.Describe(check);
        if (!await _contentFilter.IsAllowedAsync(clean, _room.ContentPolicy, _cts.Token)) return "That answer is not allowed.";

        lock (_gate)
        {
            // Checked again: the filter took time, and this must not land in the next round.
            if (!_writing || _prompt != prompt) return "Writing time is over.";
            _answers[playerId] = clean;
        }

        await UpdateProgressAsync();
        return null;
    }

    // ---------------------------------------------------------------- the lineup

    /// <summary>
    /// Shuffles the round's answers into numbered cards. False when fewer than two humans wrote one: with only the AI's
    /// cards on the table a pick would mean nothing, and the author of a lone human card could not help but find the AI. One
    /// is enough when only one human is still here, so that they can play on.
    /// </summary>
    private bool DealCards(int round)
    {
        lock (_gate)
        {
            Dictionary<Guid, PlayerSeat> seats = _room.GetSeats().ToDictionary(s => s.Id);
            _cards = _random.Shuffled(_answers)
                .Select((a, i) => new Card((i + 1).ToString(), a.Key, a.Value, seats[a.Key].IsBot))
                .ToArray();
            _picks.Clear();
            _lockedMs.Clear();
            _botsPicked.Clear();
            int needed = seats.Values.Count(s => !s.IsBot && s.Connected) > 1 ? 2 : 1;
            if (_cards.Count(c => !c.WasAi) >= needed) return true;
        }

        _logger.LogInformation("Room {Room}: too few people answered in round {Round}, so it is skipped", _room.Code, round);
        return false;
    }

    private async Task RunLineupAsync(int round)
    {
        bool chat = round >= _opt.ChatFromRound;
        TimeSpan duration = LineupTime(round);
        LineupData data;
        lock (_gate)
        {
            _picking = true;
            _stageDone.Reset();
            OpenChat(chat);
            CardScoring.Rules rules = RulesOf(round);
            LineupScoring scoring = new((int)duration.TotalMilliseconds, _opt.FullPointsMs, CardScoring.Points(1, 0, rules.Least, rules), rules.WrongCost);
            data = new LineupData(round, _opt.Rounds, _prompt, rules.Value, chat, scoring, _cards.Select(c => new LineupCard(c.Id, c.Text)).ToArray());
        }

        await _stages.EnterAsync(TuringTownStages.Lineup, round, 0, duration, data);
        await TellOwnCardsAsync();
        await UpdateProgressAsync();

        // Everyone has locked in: on to the reveal.
        await _clock.RunStageAsync(duration, _stageDone.Task, ct => chat
            ? [.. BotSeats().Select(bot => BotPickAsync(bot, duration, ct)), .. WritingBots(round).Select(bot => BotChatLoopAsync(bot, round, ct))]
            : BotSeats().Select(bot => BotPickAsync(bot, duration, ct)));
    }

    private TimeSpan LineupTime(int round) => TimeSpan.FromSeconds(
        round >= _opt.Rounds ? _opt.FinalLineupSeconds : round >= _opt.ChatFromRound ? _opt.LineupSeconds : _opt.QuietLineupSeconds);

    private CardScoring.Rules RulesOf(int round) => _opt.RulesOf(round, _room.GetSeats().Count(s => !s.IsBot));

    /// <summary>A player marks the cards they think an AI wrote. They can change them until they lock in.</summary>
    public Task<string?> PickAsync(Guid playerId, IReadOnlyList<string?>? cardIds) => Task.FromResult(Mark(playerId, cardIds, lockIn: false));

    /// <summary>A player locks in their cards. It is final: how long they took decides what a right one pays.</summary>
    public async Task<string?> LockInAsync(Guid playerId, IReadOnlyList<string?>? cardIds)
    {
        if (Mark(playerId, cardIds, lockIn: true) is { } error) return error;
        await UpdateProgressAsync();
        return null;
    }

    private string? Mark(Guid playerId, IReadOnlyList<string?>? cardIds, bool lockIn)
    {
        if (!_kit.TryGetHuman(playerId, out _)) return EngineKit.UnknownPlayer;
        if (_clock.IsPaused) return "The game is paused.";

        lock (_gate)
        {
            if (_room.State.Stage != TuringTownStages.Lineup || !_picking) return "Picking is over.";
            if (_lockedMs.ContainsKey(playerId)) return "You are already locked in.";
            string[] ids = (cardIds ?? []).OfType<string>().Distinct().ToArray();
            if (cardIds is null || ids.Length > _cards.Length || ids.Any(id => _cards.All(c => c.Id != id)) || (lockIn && ids.Length == 0)) return "Pick one of the cards.";
            if (_cards.Any(c => c.Author == playerId && ids.Contains(c.Id))) return "That one is yours. Pick another.";
            _picks[playerId] = ids;
            // The stage's own clock, so a pause does not count.
            if (lockIn) _lockedMs[playerId] = (int)(LineupTime(_room.State.Round) - (TimeLeft(TuringTownStages.Lineup) ?? TimeSpan.Zero)).TotalMilliseconds;
            return null;
        }
    }

    // ---------------------------------------------------------------- the reveal

    /// <summary>Scores the round and shows which cards were the AI's. Returns who the round points at as the winner.</summary>
    private async Task<Side> RunRevealAsync(int round)
    {
        bool final = round >= _opt.Rounds;
        double durationMs = LineupTime(round).TotalMilliseconds;
        LineupRevealData data;
        Side winner;
        lock (_gate)
        {
            _picking = false;
            Dictionary<Guid, PlayerSeat> seats = _room.GetSeats().ToDictionary(s => s.Id);
            CardScoring.Card[] cards = _cards.Select(c => new CardScoring.Card(c.Id, c.Author, c.WasAi)).ToArray();

            CardScoring.Rules rules = RulesOf(round);
            Dictionary<Guid, CardScoring.Pick> picks = _picks.Where(p => p.Value.Length > 0).ToDictionary(p => p.Key, p => new CardScoring.Pick(p.Value,
                _lockedMs.TryGetValue(p.Key, out int took) ? CardScoring.Speed(took, durationMs, _opt.FullPointsMs, rules.Least) : rules.Least));

            // Someone who has left did not miss; they were not there.
            int players = seats.Values.Count(s => !s.IsBot && (s.Connected || picks.ContainsKey(s.Id)));
            CardScoring.Score score = CardScoring.Round(cards, picks, players, rules, verdict: final);
            int[] catches = _lockedMs.Where(l => cards.Any(c => c.WasAi && _picks[l.Key].Contains(c.Id))).Select(l => l.Value).ToArray();
            string? accused = final ? CardScoring.Accused(cards, score.Picks, id => _suspicion[id]) : null;
            winner = _cards.FirstOrDefault(c => c.Id == accused) is { WasAi: true } ? Side.Humans : Side.Ai;

            ScoreSaboteur(seats, final ? accused : CardScoring.MostPicked(score.Picks), final);
            foreach ((Guid seat, int points) in score.Seats) _points.Add(seat, points);
            _aiPoints += score.Ai;
            foreach (Card card in _cards) _suspicion.Add(card.Author, score.Picks[card.Id]);
            _played.Add(new PlayedRound(round, _prompt, _cards, score, players));

            data = new LineupRevealData(round, _opt.Rounds, _prompt, rules.Value,
                _cards.Select(c => new RevealedCard(c.Id, c.Text, score.Picks[c.Id], c.WasAi)).ToArray(), score.Spotted, players)
            {
                Final = final,
                FastestMs = catches.Length > 0 ? catches.Min() : null,
                NextValue = final ? null : _opt.ValueOf(round + 1),
                Accused = accused
            };
            _history.Add(new RoundOutcome(round, _prompt, data.Cards));
            FeelTheRound(data);
        }

        // The whole room is about to see this, so the AI team may remember it for the rest of the night.
        foreach (RevealedCard card in data.Cards.Where(c => c.WasAi))
            _night?.AddHighlight($"Turing Town: an AI answered \"{card.Text}\" to \"{data.Prompt}\" and {card.Picks} of {data.Players} players spotted it.");

        TimeSpan duration = TimeSpan.FromSeconds(_opt.RevealSeconds);
        await _stages.EnterAsync(TuringTownStages.Reveal, round, 0, duration, data);
        await TellOwnCardsAsync();
        await _clock.WaitAsync(duration);
        return winner;
    }

    /// <summary>
    /// The Saboteur earns the AI points for a card that tops a round (once), and more for being the last round's accused.
    /// Nobody is told until the night's Finale. Call with the gate held.
    /// </summary>
    private void ScoreSaboteur(IReadOnlyDictionary<Guid, PlayerSeat> seats, string? topCard, bool final)
    {
        if (_cards.FirstOrDefault(c => c.Id == topCard) is not { } card || !seats[card.Author].IsSaboteur) return;
        if (final) _saboteurPoints += _opt.SaboteurEliminatedPoints;
        else if (!_saboteurSuspected)
        {
            _saboteurSuspected = true;
            _saboteurPoints += _opt.SaboteurSuspectPoints;
        }
    }

    /// <summary>
    /// A round decided by one pick leaves a bot wired. Never anything about a bot's own card: a bot that sounds caught
    /// right after its card was turned over would point at itself. Call with the gate held.
    /// </summary>
    private void FeelTheRound(LineupRevealData reveal)
    {
        int[] top = reveal.Cards.Select(c => c.Picks).OrderDescending().Take(2).ToArray();
        if (top.Length < 2 || top[0] == 0 || top[0] - top[1] > 1) return;
        // One of the next round's writers at random (a bot with no card does not chat): bots that all perk up at once look alike.
        if (WritingBots(reveal.Round + 1) is { Length: > 0 } bots) _moods.Feel(_random.Pick(bots).Id, MoodEvent.CloseVote);
    }

    // ---------------------------------------------------------------- results

    private async Task RunResultsAsync(Side side)
    {
        // The word the clients and the archive use for the winning side (the wire says "Bots", not "Ai").
        string winner = side == Side.Humans ? "Humans" : "Bots";
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        // Every bot is shown; the night's Saboteur stays a human here until the Finale.
        IReadOnlyList<RoleReveal> roles = seats.Select(s => new RoleReveal(s.Id, s.Alias, s.IsBot)).ToArray();
        Guid[] bots = roles.Where(r => r.WasBot).Select(r => r.PlayerId).ToArray();

        ResultsData data;
        lock (_gate)
        {
            Dictionary<Guid, string> aliases = seats.ToDictionary(s => s.Id, s => s.Alias);
            data = new ResultsData(winner, roles, _points.Standings(seats), _played
                .Select(r => new AuthoredRound(r.Round, r.Prompt, r.Cards
                    .Select(c => new AuthoredCard(c.Text, c.Author, aliases[c.Author], c.WasAi, r.Score.Picks[c.Id])).ToArray()))
                .ToArray());
            LogDetection();
        }
        ArchiveInBackground(data);

        TimeSpan duration = TimeSpan.FromSeconds(_opt.ResultsSeconds);
        await _stages.EnterAsync(TuringTownStages.Results, 0, 0, duration, data, bots);
        lock (_gate)
            _unmasked.UnionWith(bots);
        await _clock.WaitAsync(duration, _results.Done);
    }

    /// <summary>
    /// How well the room told the AI apart, next to what blind guessing would score, for tuning the bots. Numbers only.
    /// Call with the gate held.
    /// </summary>
    private void LogDetection()
    {
        foreach (PlayedRound r in _played)
        {
            (int right, int picks) = r.Score.Found;
            if (picks == 0) continue;
            double chance = r.Cards.Count(c => c.WasAi) / (double)Math.Max(1, r.Cards.Count - 1);
            _logger.LogInformation("Turing Town round {Round}: {Spotted} of {Picks} picks found the AI ({Rate:P0}, chance {Chance:P0}, {Cards} cards)",
                r.Round, right, picks, right / (double)picks, chance, r.Cards.Count);
        }
    }

    /// <summary>
    /// Hands the finished game to the (opt-in) transcript archive. Aliases and game text only: no ids, no tokens. It runs in
    /// the background so a slow store never holds up the Results screen.
    /// </summary>
    private void ArchiveInBackground(ResultsData results)
    {
        GameArchive archive;
        lock (_gate)
        {
            archive = new GameArchive(
                _gameId,
                _clock.UtcNow,
                results.Winner,
                results.Roles.Select(r => new ArchivedPlayer(r.Alias, r.WasBot ? "Bot" : "Human")).ToArray(),
                results.Rounds.Select(r => new ArchivedRound(r.Round, r.Prompt, r.Cards.Select(c => new ArchivedCard(c.Alias, c.Text, c.Picks)).ToArray())).ToArray(),
                _archiveChat.ToArray());
        }

        _archiveTask = Task.Run(async () =>
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
            try
            {
                await _archive.ArchiveAsync(archive, timeout.Token);
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogWarning(ex, "Room {Room}: archiving the finished game was canceled or timed out", _room.Code);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Room {Room}: could not archive the finished game", _room.Code);
            }
        });
    }
}
