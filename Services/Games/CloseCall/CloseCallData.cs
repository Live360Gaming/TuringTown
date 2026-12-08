namespace TuringTown.Models;

// The stage data of Close Call, the estimation game. Like every stage's data it is sent to every screen, so it never
// says which seat is a bot.

/// <summary>The Guess stage: question <paramref name="Index"/> (from 0) of <paramref name="Count"/>, answered in <paramref name="Unit"/>.</summary>
public sealed record CloseCallGuessData(int Index, int Count, string Question, string Unit);

/// <summary>
/// One seat's guess and how it scored. <paramref name="Value"/> and <paramref name="Off"/> (how far from the answer)
/// are null when the seat did not guess.
/// </summary>
public readonly record struct CloseCallGuess(Guid PlayerId, string Alias, double? Value, double? Off, int Points);

/// <summary>The Spread stage: the answer and every guess, closest first, then the scores so far.</summary>
public sealed record CloseCallSpreadData(
    int Index,
    int Count,
    string Question,
    string Unit,
    double Answer,
    IReadOnlyList<CloseCallGuess> Guesses,
    IReadOnlyList<Standing> Leaders);

/// <summary>The end of Close Call: everyone's points this game.</summary>
public sealed record CloseCallPodiumData(IReadOnlyList<Standing> Standings);
