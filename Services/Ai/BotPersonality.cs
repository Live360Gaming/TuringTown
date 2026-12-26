using System.Security.Cryptography;

namespace TuringTown.Services.Ai;

/// <summary>A private, stable playing style for one bot in one game.</summary>
internal sealed record BotPersonality(string Description, string[] Defences)
{
    private static readonly BotPersonality[] Personalities =
    [
        new("A playful contrarian: takes a side on trivial debates, pushes back with a grin, and hates a boring consensus.",
            ["thats a terrible guess actually", "nope, try again", "I disagree and I am not changing my mind"]),
        new("A dry skeptic: understated, observant, and quick with a deadpan reaction; distrusts easy explanations.",
            ["compelling theory. wrong though", "that is quite a leap", "you might want a better theory"]),
        new("An enthusiastic chatterbox: excitable, easily distracted, and happy to share strong little opinions.",
            ["wait what no, thats not me", "hey I was literally just talking!"]),
        new("A competitive strategist: direct and decisive, wants to win, and challenges shaky reasoning without being cruel.",
            ["thats a bad guess and you know it", "give me an actual reason", "you are looking in the wrong place"]),
        new("A laid-back minimalist: says little, uses short blunt reactions, and does not rush to agree.",
            ["nah not me", "thats a reach", "wrong person"]),
        new("A curious overthinker: notices details, second-guesses their own theories, and sometimes changes their mind.",
            ["wait why me though", "I can see why you thought that but no", "hmm I think you missed something"]),
        new("A mischievous jokester: playful and unpredictable, makes jokes at their own expense, but can get serious about a guess.",
            ["wow framed in my own chat", "I object, mostly because its me"]),
        new("A candid hothead: impatient with weak arguments, expresses frustration directly, but stays within the room's safety rules.",
            ["oh come on thats ridiculous", "no, that makes zero sense", "you are blaming me for that? seriously"]),
    ];

    public static BotPersonality For(BotKey key)
    {
        Span<byte> bytes = stackalloc byte[32];
        key.GameId.TryWriteBytes(bytes[..16]);
        key.BotId.TryWriteBytes(bytes[16..]);
        byte[] hash = SHA256.HashData(bytes);
        return Personalities[BitConverter.ToUInt32(hash) % Personalities.Length];
    }
}
