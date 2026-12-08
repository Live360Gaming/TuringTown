using System.Security.Cryptography;

namespace TuringTown.Services.Ai;

/// <summary>
/// A per-game random string a model is told never to write. If it comes back, the prompt is leaking. Every game's AI
/// calls use the same one for the same game.
/// </summary>
public static class PromptCanary
{
    // New for every process, so a canary seen in one run says nothing about the next.
    private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);

    public static string For(Guid gameId) =>
        "zq" + Convert.ToHexString(HMACSHA256.HashData(ProcessKey, gameId.ToByteArray()))[..12].ToLowerInvariant();
}
