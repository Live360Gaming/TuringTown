using System.Collections;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// A running count per seat: a game's points, or a tally for an accolade (right answers, votes won). A seat with
/// nothing counted yet is not listed. It has no lock of its own: guard it with the owner's lock, like the rest of its state.
/// </summary>
internal sealed class SeatPoints : IEnumerable<KeyValuePair<Guid, int>>
{
    private readonly Dictionary<Guid, int> _counts = [];

    /// <summary>The seat's count so far (0 if none).</summary>
    public int this[Guid seat] => _counts.GetValueOrDefault(seat);

    /// <summary>Adds <paramref name="amount"/> (which may be negative) to the seat's count.</summary>
    public void Add(Guid seat, int amount = 1) => _counts[seat] = _counts.GetValueOrDefault(seat) + amount;

    /// <summary>Every seat with its count, most first (see <see cref="EngineKit.Standings"/>).</summary>
    public IReadOnlyList<Standing> Standings(IEnumerable<PlayerSeat> seats) => EngineKit.Standings(seats, _counts);

    /// <summary>The counts as a game's awards, one per seat that has one.</summary>
    public Award[] Awards(string reason) => _counts.Select(c => Award.ForSeat(c.Key, c.Value, reason)).ToArray();

    public IEnumerator<KeyValuePair<Guid, int>> GetEnumerator() => _counts.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
