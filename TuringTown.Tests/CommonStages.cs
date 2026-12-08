using TuringTown.Models;

namespace TuringTown.Tests;

/// <summary>
/// Stage names several games share, for tests about "a game" in general (the made-up games of the night tests, the
/// contract tests). Core code has no such class: each game declares its own.
/// </summary>
public static class CommonStages
{
    public const Stage Tutorial = Stage.Tutorial;
    public const Stage Results = Stage.Results;
}
