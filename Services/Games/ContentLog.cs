using Microsoft.Extensions.Logging;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// One line per game that says whether its content was written by the AI or is built-in, and why. When a room says "that did
/// not seem AI-written", this is where to look.
/// </summary>
internal static class ContentLog
{
    /// <param name="what">What was written, for example "Turing Town prompts".</param>
    /// <param name="ready">Whether the writing was done in time.</param>
    /// <param name="ai">How many the AI wrote that can be used.</param>
    /// <param name="needed">How many the game needs.</param>
    public static void Report(ILogger logger, RoomCode room, string what, NightContext? night, bool ready, int ai, int needed) =>
        logger.LogInformation("Room {Room}: {What}: {Source}", room, what, Describe(night, ready, ai, needed));

    /// <summary>The AI's content came in after the game had started on built-in content.</summary>
    public static void ReportLate(ILogger logger, RoomCode room, string what, NightContext? night, int ai)
    {
        if (night is { UsesAi: true } && ai > 0)
            logger.LogInformation("Room {Room}: {What}: AI-written from here on ({Ai} came in late)", room, what, ai);
    }

    internal static string Describe(NightContext? night, bool ready, int ai, int needed) =>
        night is not { UsesAi: true } ? "built-in (this night runs on the offline AI: the provider is not Foundry, or its limits were reached)"
        : !ready ? "built-in for now (the AI was not done in time)"
        : ai == 0 ? "built-in (the AI failed, or wrote none that could be used)"
        : ai >= needed ? $"AI-written ({ai} for {needed})"
        : $"AI-written ({ai} for {needed}, the rest built-in)";
}
