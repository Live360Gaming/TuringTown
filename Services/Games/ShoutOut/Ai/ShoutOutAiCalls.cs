namespace TuringTown.Services.Ai;

/// <summary>
/// The kinds of model call Shout Out makes, with their defaults (settings keys <c>Ai:Calls:&lt;Kind&gt;</c>): the trivia
/// (written during its tutorial and category vote) and the check that answers it cold.
/// </summary>
public static class ShoutOutAiCalls
{
    public static AiCall Trivia { get; } = new("Trivia", () => new() { ReasoningEffort = "medium", MaxOutputTokens = 5000, TimeoutMs = 30000 });
    public static AiCall TriviaCheck { get; } = new("TriviaCheck", () => new() { ReasoningEffort = "low", MaxOutputTokens = 1500, TimeoutMs = 15000 });

    public static AiCall[] All { get; } = [Trivia, TriviaCheck];
}
