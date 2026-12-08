namespace TuringTown.Services.Games;

/// <summary>
/// How one game ended, in the game's own terms: the points it awards for the night. The night turns awards into its
/// standings and the Humans vs AI totals, so a game can score any way it likes (single winners, its own teams, ties, a
/// goal everyone shares) without a change to the night. A game never resets the room.
/// </summary>
/// <param name="Completed">False when the game failed or was cancelled; the night then ends.</param>
/// <param name="Awards">The points the game gives for the night.</param>
/// <param name="Unmasked">Bots whose reveal was announced during the game.</param>
public sealed record GameResult(
    bool Completed,
    IReadOnlyList<Award> Awards,
    IReadOnlyList<Guid> Unmasked)
{
    public static GameResult Failed { get; } = new(false, [], []);

    /// <summary>
    /// Public labels for seats, once the game is over (such as <see cref="SeatTag.Imposter"/>). Shown at the Finale, never
    /// counted in a team total.
    /// </summary>
    public IReadOnlyDictionary<Guid, string> SeatTags { get; init; } = new Dictionary<Guid, string>();

    /// <summary>The points each seat was awarded, added up. <paramref name="personal"/> false leaves out personal awards.</summary>
    public IReadOnlyDictionary<Guid, int> SeatPoints(bool personal = true)
    {
        Dictionary<Guid, int> points = [];
        foreach (Award award in Awards)
            if (award.Recipient is AwardRecipient.Seat seat && (personal || !award.Personal))
                points[seat.PlayerId] = points.GetValueOrDefault(seat.PlayerId) + award.Points;
        return points;
    }
}

/// <summary>Points for a seat or a side, with the reason the screens can show.</summary>
public sealed record Award(AwardRecipient Recipient, int Points, string Reason)
{
    /// <summary>
    /// A seat award that counts in the standings only, never in a team total (a bonus one player earned against their
    /// own side, such as Turing Town's Imposter).
    /// </summary>
    public bool Personal { get; init; }

    public static Award ForSeat(Guid playerId, int points, string reason) => new(new AwardRecipient.Seat(playerId), points, reason);

    public static Award ForTeam(Side side, int points, string reason) => new(new AwardRecipient.Team(side), points, reason);
}

/// <summary>Who an <see cref="Award"/> goes to.</summary>
public abstract record AwardRecipient
{
    private AwardRecipient()
    {
    }

    /// <summary>One seat. It counts in the standings and, averaged per seat, in that seat's team total.</summary>
    public sealed record Seat(Guid PlayerId) : AwardRecipient;

    /// <summary>A whole side. It counts in that side's total only.</summary>
    public sealed record Team(Side Side) : AwardRecipient;
}

public enum Side
{
    Humans,
    Ai
}

/// <summary>The seat tags the night's screens know how to show.</summary>
public static class SeatTag
{
    /// <summary>A human who secretly played for the other side. The Finale marks them (<c>RoleReveal.Imposter</c>).</summary>
    public const string Imposter = "imposter";
}
