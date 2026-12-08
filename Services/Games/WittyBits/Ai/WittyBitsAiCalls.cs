namespace TuringTown.Services.Ai;

/// <summary>
/// The kinds of model call Witty Bits makes, with their defaults (settings keys <c>Ai:Calls:&lt;Kind&gt;</c>): the
/// prompts (during its tutorial), and a bot's answer and vote (each inside a timed stage, with the scripted bot as the
/// fallback).
/// </summary>
public static class WittyBitsAiCalls
{
    public static AiCall WittyPrompts { get; } = new("WittyPrompts", () => new() { ReasoningEffort = "medium", MaxOutputTokens = 4000, TimeoutMs = 30000 });
    public static AiCall WittyAnswer { get; } = new("WittyAnswer", () => new() { ReasoningEffort = "low", MaxOutputTokens = 600, TimeoutMs = 12000 });
    public static AiCall WittyVote { get; } = new("WittyVote", () => new() { ReasoningEffort = "minimal", MaxOutputTokens = 300, TimeoutMs = 8000 });

    public static AiCall[] All { get; } = [WittyPrompts, WittyAnswer, WittyVote];
}
