namespace TuringTown.Services.Games;

/// <summary>
/// How one game ended, in the game's own terms: the points it awards for the night. The night turns awards into its
/// standings and the Humans vs AI totals, so a game can score any way it likes (single winners, its own teams, ties, a
/// goal everyone shares) without a change to the night. A game never resets the room.
/// </summary>
/// <param name="Completed">False when the game failed or was cancelled. A failed game is skipped: the night goes on without its points.</param>
/// <param name="Awards">The points the game gives for the night.</param>
/// <param name="Unmasked">Bots whose reveal was announced during the game.</param>
public sealed record GameResult(
    bool Completed,
    IReadOnlyList<Award> Awards,
    IReadOnlyList<Guid> Unmasked)
{
    public static GameResult Failed { get; } = new(false, [], []);

    /// <summary>The game's best moments, shown again at the Finale (when every role is public). Never shown before it.</summary>
    public IReadOnlyList<Highlight> Highlights { get; init; } = [];

    /// <summary>Awards the game would give; the night picks a few for the Finale, at most one per player.</summary>
    public IReadOnlyList<Accolade> Accolades { get; init; } = [];

    /// <summary>The points each seat was awarded, added up.</summary>
    public IReadOnlyDictionary<Guid, int> SeatPoints()
    {
        Dictionary<Guid, int> points = [];
        foreach (Award award in Awards)
            if (award.Recipient is AwardRecipient.Seat seat)
                points[seat.PlayerId] = points.GetValueOrDefault(seat.PlayerId) + award.Points;
        return points;
    }
}

/// <summary>Points for a seat or a side, with the reason the screens can show.</summary>
public sealed record Award(AwardRecipient Recipient, int Points, string Reason)
{
    public static Award ForSeat(Guid playerId, int points, string reason) => new(new AwardRecipient.Seat(playerId), points, reason);

    public static Award ForTeam(Side side, int points, string reason) => new(new AwardRecipient.Team(side), points, reason);
}

/// <summary>Who an <see cref="Award"/> goes to.</summary>
public abstract record AwardRecipient
{
    private AwardRecipient()
    {
    }

    /// <summary>
    /// One seat. It counts in the standings and, averaged per seat, in that seat's team total (the Saboteur's counts for
    /// the AI). A game that rewards the Saboteur gives a side award instead: a seat award shows in the standings.
    /// </summary>
    public sealed record Seat(Guid PlayerId) : AwardRecipient;

    /// <summary>A whole side. It counts in that side's total only.</summary>
    public sealed record Team(Side Side) : AwardRecipient;
}

public enum Side
{
    Humans,
    Ai
}

/// <summary>
/// A moment of a game worth showing again at the Finale: <paramref name="Title"/> ("Crowd favourite"), the words
/// (<paramref name="Text"/>: an answer, a question), a short line under them (<paramref name="Detail"/>) and the player it
/// is about, if any. Words a player wrote have already passed the content filter in the game.
/// </summary>
public sealed record Highlight(string Title, string Text, string? Detail = null, Guid? PlayerId = null);

/// <summary>
/// An award a game would give a player, such as "Funniest" for the most votes in Witty Bits. <paramref name="Score"/>
/// ranks it against the same award's other candidates; <paramref name="Reason"/> is the line the TV shows.
/// </summary>
public sealed record Accolade(string Title, Guid PlayerId, double Score, string Reason);
