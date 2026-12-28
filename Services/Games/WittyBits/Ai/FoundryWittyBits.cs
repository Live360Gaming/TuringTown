using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// Writes Witty Bits prompts with a language model. Not a player: no persona and no game context, only the tone, the
/// count and a variety seed. The engine validates the result (<see cref="WittyPromptValidator"/>) and uses the
/// built-in prompts if it is not valid. Wrap it in <see cref="FallbackWittyPromptGenerator"/>.
/// </summary>
public sealed class FoundryWittyPromptGenerator(ILlmClient llm, BotPrompts prompts, IOptions<AiOptions> options) : IWittyPromptGenerator
{
    // Where some of a game's prompts are set, drawn at random: without them the model writes about the same few things every
    // night (the fridge, the dentist, the pirate).
    private static readonly string[] Settings =
    [
        "a museum after closing", "a school play", "a lost-and-found box", "a very small airline", "a haunted house with bad reviews",
        "a village talent show", "a submarine", "a petting zoo", "a wedding speech", "a lighthouse",
        "a cooking show", "a knight's day off", "a lemonade stand", "a bowling team", "a moving company",
        "a magician's assistant", "a camping trip", "an elevator", "a garage sale", "a ghost's to-do list",
        "a weather forecast", "a dog show", "a time traveler's luggage", "a royal family of pigeons", "a self-help book",
        "a bus that is always late", "a snow globe", "a detective with one clue", "a volcano's customer service line", "a new gym",
        "a treasure map", "a choir with no singers", "an alien's first day at work", "a mattress store", "a school cafeteria",
    ];

    public async Task<IReadOnlyList<WittyPrompt>> GenerateAsync(WittyPromptRequest request, CancellationToken ct)
    {
        string system = prompts.Render("witty-prompts-system", new Dictionary<string, string> { ["tone"] = prompts.Tone(request.Policy) });
        string user = prompts.Render("witty-prompts-task", new Dictionary<string, string>
        {
            ["count"] = request.Count.ToString(),
            ["settings"] = string.Join("; ", CryptoRandomSource.Instance.Shuffled(Settings).Take(8)),
            ["tone_requirement"] = request.Policy.FamilyFriendly
                ? "Every prompt must be suitable for the requested tone."
                : "Include a few cheeky prompts marked mature, while following the safety rules.",
            ["seed"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(4))
        });

        JsonObject prompt = AgentJson.Object(("text", AgentJson.String()), ("mature", new JsonObject { ["type"] = "boolean" }));
        JsonObject schema = AgentJson.Object(("prompts", new JsonObject { ["type"] = "array", ["items"] = prompt }));

        LlmResult result = await llm.CompleteAsync(
            options.Value.Calls.Request(WittyBitsAiCalls.WittyPrompts, system, user, LlmJsonSchema.Of("witty_prompts", schema)), ct);

        return Parse(result.Text);
    }

    internal static IReadOnlyList<WittyPrompt> Parse(string json) =>
        AgentJson.Parse(json).GetProperty("prompts").EnumerateArray()
            .Select(p => new WittyPrompt(PromptText.NormalizeDashes(PromptText.Sanitize(p.GetProperty("text").GetString(), 200)).Trim(), p.GetProperty("mature").GetBoolean()))
            .ToArray();
}

/// <summary>
/// A Witty Bits bot on Azure AI Foundry. It writes in the room's sense of humour (from the night's highlights), votes
/// for what the room will laugh at, and chats like a guest. Its answers and lines pass the same checks as a human's,
/// plus the leak guard. Wrap it in <see cref="FallbackWittyBotAgent"/>.
/// </summary>
public sealed class FoundryWittyBotAgent(ILlmClient llm, BotPrompts prompts, IOptions<AiOptions> options) : IWittyBotAgent
{
    public async Task<string?> WriteAnswerAsync(WittyAnswerRequest request, CancellationToken ct)
    {
        string system = System(request.Key, request.Policy);
        string user = prompts.Render("witty-answer-task", new Dictionary<string, string>
        {
            ["alias"] = request.Alias,
            ["night"] = PromptJson.Night(request.Night),
            ["taken"] = PromptJson.Serialize(request.Taken.TakeLast(30).Select(t => PromptText.Sanitize(t, 100))),
            ["prompt"] = PromptJson.Serialize(request.Prompt),
            ["max_length"] = request.MaxLength.ToString()
        });

        LlmResult result = await llm.CompleteAsync(options.Value.Calls.Request(WittyBitsAiCalls.WittyAnswer, system, user,
            LlmJsonSchema.Of("witty_answer", AgentJson.Object(("answer", AgentJson.String()))), request.Key.GameId.ToString("N")), ct);

        string? answer = AgentJson.Parse(result.Text).GetProperty("answer").GetString();
        if (string.IsNullOrWhiteSpace(answer)) return null;

        answer = PromptText.NormalizeDashes(answer).Trim().Trim('"', '\'').Trim();
        return BotOutputGuard.IsBad(answer, PromptCanary.For(request.Key.GameId), system) ? null : answer;
    }

    public async Task<string?> VoteAsync(WittyVoteRequest request, CancellationToken ct)
    {
        string[] ids = request.Answers.Where(a => !a.Missing).Select(a => a.Id).ToArray();
        if (ids.Length == 0) return null;

        string system = System(request.Key, request.Policy);
        string user = prompts.Render("witty-vote-task", new Dictionary<string, string>
        {
            ["alias"] = request.Alias,
            ["night"] = PromptJson.Night(request.Night),
            ["prompt"] = PromptJson.Serialize(request.Prompt),
            ["answers"] = PromptJson.Serialize(request.Answers.Where(a => !a.Missing).Select(a => new { id = a.Id, text = PromptText.Sanitize(a.Text, 100) }))
        });

        LlmResult result = await llm.CompleteAsync(options.Value.Calls.Request(WittyBitsAiCalls.WittyVote, system, user,
            LlmJsonSchema.Of("witty_vote", AgentJson.Object(("choice", AgentJson.Enum(ids)))), request.Key.GameId.ToString("N")), ct);

        string? choice = AgentJson.Parse(result.Text).GetProperty("choice").GetString();
        return ids.Contains(choice) ? choice : null;
    }

    public async Task<string?> ChatAsync(WittyChatRequest request, CancellationToken ct)
    {
        string system = System(request.Key, request.Policy);
        string user = prompts.Render("witty-chat-task", new Dictionary<string, string>
        {
            ["alias"] = request.Alias,
            ["night"] = PromptJson.Night(request.Night),
            ["moment"] = request.Moment switch
            {
                WittyChatMoment.Writing => "Everyone is writing their answers on their phones right now. <prompts> are the prompts you are answering.",
                WittyChatMoment.Result => "The votes for the prompt in <prompts> are in, and the TV now shows who wrote each answer, so everyone knows which one was yours. React to how yours did.",
                _ => request.OwnMatchup
                    ? "The answers to the prompt in <prompts> are on the TV and the others are voting. One of them is YOURS: never say or hint which one, and never ask anyone to vote for it."
                    : "The answers to the prompt in <prompts> are on the TV, with no names, and everyone is voting for the funnier one.",
            },
            ["personality"] = PromptJson.Serialize(BotPersonality.For(request.Key).Description),
            ["mood"] = request.Mood ?? "",
            ["result"] = request.Result,
            ["prompts"] = PromptJson.Serialize(request.Prompts.Select(p => PromptText.Sanitize(p, 200))),
            ["answers"] = PromptJson.Serialize(request.Answers.Where(a => !a.Missing).Select(a => new { id = a.Id, text = PromptText.Sanitize(a.Text, 100) })),
            ["chat"] = PromptJson.Lines(request.Recent),
            ["max_length"] = request.MaxLength.ToString()
        });

        LlmResult result = await llm.CompleteAsync(
            options.Value.Calls.Request(WittyBitsAiCalls.WittyChat, system, user, null, request.Key.GameId.ToString("N")), ct);

        string[] others = request.Recent.Select(l => l.Alias).Where(a => a != request.Alias).Distinct().ToArray();
        ChatLine[] own = request.Recent.Where(l => l.Alias == request.Alias).ToArray();
        GuardResult guarded = BotOutputGuard.CheckChat(result.Text, new GuardInput(
            PromptCanary.For(request.Key.GameId), system, request.Alias, others, request.MaxLength, own, request.Recent));
        return guarded.Text;
    }

    private string System(BotKey key, Models.ContentPolicy policy) => prompts.Render("witty-system", new Dictionary<string, string>
    {
        ["canary"] = PromptCanary.For(key.GameId),
        ["tone"] = prompts.Tone(policy)
    });

    /// <summary>The night as quoted JSON (its highlights are player text), or null outside a game night.</summary>
}
