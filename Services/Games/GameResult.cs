using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// How one game ended, in the game's own terms: its standings for its own screens, and the points it awards for the
/// night. The night turns awards into its standings and the Humans vs AI totals, so a game can score any way it likes
/// (single winners, its own teams, ties, a goal everyone shares) without a change to the night.
/// Not used yet: phase D3 of the game-independence plan replaces <see cref="GameOutcome"/> with it.
/// </summary>
/// <param name="Completed">False when the game failed or was cancelled; the night then ends.</param>
/// <param name="Standings">The game's own standings, for its own screens.</param>
/// <param name="Awards">The points the game gives for the night.</param>
/// <param name="Unmasked">Bots whose reveal was announced during the game.</param>
public sealed record GameResult(
    bool Completed,
    IReadOnlyList<Standing> Standings,
    IReadOnlyList<Award> Awards,
    IReadOnlyList<Guid> Unmasked)
{
    public static GameResult Failed { get; } = new(false, [], [], []);

    /// <summary>
    /// Public labels for seats, once the game is over (such as <c>imposter</c>). Shown at the Finale, never counted in a
    /// team total.
    /// </summary>
    public IReadOnlyDictionary<Guid, string> SeatTags { get; init; } = new Dictionary<Guid, string>();
}

/// <summary>Points for a seat or a side, with the reason the screens can show.</summary>
public sealed record Award(AwardRecipient Recipient, int Points, string Reason);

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
