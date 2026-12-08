namespace TuringTown.Services.Ai;

/// <summary>The kinds of model call Turing Town makes, with their defaults (settings keys <c>Ai:Calls:&lt;Kind&gt;</c>).</summary>
public static class TuringTownAiCalls
{
    public static AiCall Chat { get; } = new("Chat", () => new() { ReasoningEffort = "high", MaxOutputTokens = 1000, TimeoutMs = 8000 });
    public static AiCall Vote { get; } = new("Vote", () => new() { ReasoningEffort = "low", MaxOutputTokens = 1000, TimeoutMs = 8000 });
    public static AiCall Onboarding { get; } = new("Onboarding", () => new() { ReasoningEffort = "low", MaxOutputTokens = 1500, TimeoutMs = 15000 });

    // Medium: the form is written with no context from earlier games, so the extra reasoning buys variety. It runs during
    // the tutorial, so the latency is hidden.
    public static AiCall Questions { get; } = new("Questions", () => new() { ReasoningEffort = "medium", MaxOutputTokens = 5000, TimeoutMs = 30000 });
    public static AiCall RoundNotes { get; } = new("RoundNotes", () => new() { ReasoningEffort = "low", MaxOutputTokens = 1500, TimeoutMs = 15000 });

    // The show host: the run sheet (during the tutorial) and the hot topic (while the room judges the five answers).
    public static AiCall Show { get; } = new("Show", () => new() { ReasoningEffort = "low", MaxOutputTokens = 3000, TimeoutMs = 25000 });
    public static AiCall ShowTopic { get; } = new("ShowTopic", () => new() { ReasoningEffort = "low", MaxOutputTokens = 800, TimeoutMs = 15000 });

    public static AiCall[] All { get; } = [Chat, Vote, Onboarding, Questions, RoundNotes, Show, ShowTopic];
}
