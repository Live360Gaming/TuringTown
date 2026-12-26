namespace TuringTown.Services.Ai;

/// <summary>The kinds of model call Turing Town makes, with their defaults (settings keys <c>Ai:Calls:&lt;Kind&gt;</c>).</summary>
public static class TuringTownAiCalls
{
    public static AiCall Chat { get; } = new("Chat", () => new() { ReasoningEffort = "low", MaxOutputTokens = 2500, TimeoutMs = 8000 });

    // A bot starts its card with at least TuringTown:BotAnswerLatestMs left to write, so this must stay well under that.
    public static AiCall Answer { get; } = new("Answer", () => new() { ReasoningEffort = "low", MaxOutputTokens = 1500, TimeoutMs = 8000 });

    // The show host: the prompts (during the hook) and the last prompt (while the room plays the round before it).
    public static AiCall Show { get; } = new("Show", () => new() { ReasoningEffort = "low", MaxOutputTokens = 3000, TimeoutMs = 25000 });
    public static AiCall ShowTopic { get; } = new("ShowTopic", () => new() { ReasoningEffort = "low", MaxOutputTokens = 800, TimeoutMs = 15000 });

    public static AiCall[] All { get; } = [Chat, Answer, Show, ShowTopic];
}
