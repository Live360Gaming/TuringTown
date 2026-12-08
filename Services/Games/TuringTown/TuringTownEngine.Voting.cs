using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// Voting: counting the votes and deciding who, if anyone, is voted out.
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
}
