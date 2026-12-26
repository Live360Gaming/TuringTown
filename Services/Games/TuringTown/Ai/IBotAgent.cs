using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <param name="RoomAnswers">What the others have written for this prompt so far, with no names or ids, so the bot's card can
/// fit in with theirs. Another bot's card may be among them, and nothing says so. Untrusted player text.</param>
public sealed record AnswerRequest(
    ContentPolicy Policy,
    string Prompt,
    IReadOnlyList<string> RoomAnswers,
    int MaxLength,
    BotContext Context)
{
    /// <summary>
    /// One of the room's answers, whose form (length, capitals, punctuation) this card should take, or null when there is
    /// none yet. Untrusted player text.
    /// </summary>
    public string? WriteLike { get; init; }

    /// <summary>What this bot wrote for the prompt already and the engine could not use.</summary>
    public IReadOnlyList<string> Refused { get; init; } = [];
}

/// <param name="Prompt">The round's prompt.</param>
/// <param name="Cards">The cards on the TV.</param>
/// <param name="OwnCardId">Which of them the bot wrote. It must never let that show.</param>
/// <param name="Mentions">Lines that @mentioned this bot since it last spoke. Answering them is the most natural thing to say.</param>
public sealed record ChatRequest(
    ContentPolicy Policy,
    string Prompt,
    IReadOnlyList<LineupCard> Cards,
    string OwnCardId,
    IReadOnlyList<ChatLine> Recent,
    IReadOnlyList<ChatLine> Mentions,
    BotContext Context)
{
    /// <summary>The bot's mood from what just happened (<see cref="BotMoods.Describe"/>), or null for none.</summary>
    public string? Mood { get; init; }
}

/// <summary>
/// The AI behind the bots (a player that is secretly a bot). Every call takes the room's <see cref="ContentPolicy"/>, so the
/// Family Friendly setting cannot be forgotten (see docs/content-policy.md). Implementations must never reveal that they
/// are a bot and must never use real names or personal details.
/// </summary>
public interface IBotAgent
{
    /// <summary>
    /// The bot's card for a prompt, or null when it has nothing usable. The engine checks it like a human's, and replaces it
    /// when it is missing, refused or a near copy of another card.
    /// </summary>
    Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct);

    /// <summary>The next chat line, or null to stay quiet for now.</summary>
    Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct);
}
