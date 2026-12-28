namespace TuringTown.Services.Games;

/// <summary>The actions a Turing Town player sends through the hub's <c>Act</c>.</summary>
public static class TuringTownActions
{
    public const string Answer = "answer";
    public const string Pick = "pick";
    public const string LockIn = "lock";

    /// <summary>The stage the chat (<see cref="ChatActions"/>) is open in, from the second round on.</summary>
    public static readonly string[] ChatStages = [TuringTownStages.Lineup];

    /// <summary>The player's answer to the round's prompt, written or rewritten.</summary>
    public sealed record AnswerPayload(string? Text);

    /// <summary>
    /// The cards the player thinks an AI wrote. <see cref="Pick"/> says what is marked now and can be sent again and again;
    /// <see cref="LockIn"/> is final, and carries the cards so that no late mark can slip in after it.
    /// </summary>
    public sealed record PickPayload(string[]? CardIds);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Answer, ActionAccess.Seat, [TuringTownStages.Writing], DuplicatePolicy.Replace, typeof(AnswerPayload))
            { NotNow = "Writing time is over." },
        new(Pick, ActionAccess.Seat, [TuringTownStages.Lineup], DuplicatePolicy.Replace, typeof(PickPayload))
            { NotNow = "Picking is over." },
        new(LockIn, ActionAccess.Seat, [TuringTownStages.Lineup], DuplicatePolicy.Handler, typeof(PickPayload))
            { NotNow = "Picking is over." },
        .. ChatActions.Specs(ChatStages)
    ];
}
