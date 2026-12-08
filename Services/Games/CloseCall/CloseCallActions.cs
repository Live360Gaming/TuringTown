namespace TuringTown.Services.Games;

/// <summary>The actions a Close Call player sends through the hub's <c>Act</c>.</summary>
public static class CloseCallActions
{
    public const string Guess = "guess";

    /// <summary>Your number for the question on screen. Can be changed until guessing ends.</summary>
    public sealed record GuessPayload(double? Value);

    public static IReadOnlyList<GameActionSpec> All { get; } =
    [
        new(Guess, ActionAccess.Seat, [CloseCallStages.Guess], DuplicatePolicy.Replace, typeof(GuessPayload)) { NotNow = "Guessing is closed." }
    ];
}
