namespace TuringTown.Services.Ai;

/// <summary>
/// The kinds of model call Witty Bits makes, with their defaults (settings keys <c>Ai:Calls:&lt;Kind&gt;</c>): the
/// prompts (during its tutorial), the narrator's lines (while the room votes; nothing waits for them), and a bot's answer, vote and chat line (each inside a timed stage, with the scripted
/// bot as the fallback).
/// </summary>
public static class WittyBitsAiCalls
{
    public static AiCall WittyPrompts { get; } = new("WittyPrompts", () => new() { ReasoningEffort = "medium", MaxOutputTokens = 4000, TimeoutMs = 30000 });
    public static AiCall WittyAnswer { get; } = new("WittyAnswer", () => new() { ReasoningEffort = "low", MaxOutputTokens = 600, TimeoutMs = 12000 });
    public static AiCall WittyVote { get; } = new("WittyVote", () => new() { ReasoningEffort = "minimal", MaxOutputTokens = 300, TimeoutMs = 8000 });
    public static AiCall WittyChat { get; } = new("WittyChat", () => new() { ReasoningEffort = "low", MaxOutputTokens = 2500, TimeoutMs = 8000 });
    public static AiCall WittyNarrator { get; } = new("WittyNarrator", () => new() { ReasoningEffort = "low", MaxOutputTokens = 2500, TimeoutMs = 20000 });

    public static AiCall[] All { get; } = [WittyPrompts, WittyAnswer, WittyVote, WittyChat, WittyNarrator];
}
