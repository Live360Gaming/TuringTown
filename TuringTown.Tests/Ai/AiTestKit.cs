using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Tests;

/// <summary>
/// A model that answers from a function, so CI never needs a real one. It records every call it is given.
/// </summary>
internal sealed class FakeLlmClient : ILlmClient
{
    public List<LlmCall> Calls { get; } = [];

    /// <summary>What the "model" says. The default is a valid, harmless reply for every kind of call.</summary>
    public Func<LlmCall, string> Reply { get; set; } = DefaultReply;

    public Task<LlmResult> CompleteAsync(LlmCall call, CancellationToken ct)
    {
        lock (Calls) Calls.Add(call);
        return Task.FromResult(new LlmResult(Reply(call), 100, 20, 30, 5));
    }

    public LlmCall[] Of(string kind)
    {
        lock (Calls)
            return Calls.Where(c => c.Kind == kind).ToArray();
    }

    public static string DefaultReply(LlmCall call) => call.Kind switch
    {
        "Chat" => "hmm not sure yet",
        "Answer" => "{\"answer\":\"leftover rice honestly\"}",
        "Show" => "{\"prompts\":[\"What would you cook for a crowd?\",\"What do you always forget to pack?\",\"Name a sport you would invent\",\"What ruins a picnic?\"]}",
        "ShowTopic" => "{\"prompt\":\"Who really ate the last slice?\"}",
        _ => throw new InvalidOperationException($"No default reply for {call.Kind}.")
    };

    /// <summary>Reads a list of strings out of a schema, for example <c>properties.target.enum</c>.</summary>
    public static string[] EnumAt(LlmJsonSchema schema, params string[] path)
    {
        using JsonDocument doc = JsonDocument.Parse(schema.Json);
        JsonElement element = doc.RootElement;
        foreach (string step in path) element = element.GetProperty(step);
        return element.EnumerateArray().Select(e => e.GetString()!).ToArray();
    }
}

internal static class AiKit
{
    public static readonly ContentPolicy Family = new(true);
    public static readonly ContentPolicy Mature = new(false);

    public static IOptions<AiOptions> Options(Action<AiOptions>? configure = null)
    {
        AiOptions o = new();
        configure?.Invoke(o);
        return Microsoft.Extensions.Options.Options.Create(o);
    }

    public static FoundryBotAgent Agent(FakeLlmClient llm, Action<AiOptions>? configure = null) =>
        new(llm, new BotPrompts(), Options(configure), NullLogger<FoundryBotAgent>.Instance);

    /// <summary>A bot's context with a card of its own and some company. Each call gets its own game and bot id unless given.</summary>
    public static BotContext Ctx(string alias = "Red Apple", string[]? others = null, Guid? game = null, Guid? bot = null) =>
        TestContext.For(alias) with
        {
            Key = new BotKey(game ?? Guid.NewGuid(), bot ?? Guid.NewGuid()),
            OtherPlayers = others ?? ["Blue Kiwi", "Green Pear"],
            OwnAnswers = [new OwnAnswer("What snack could you eat forever?", "salty popcorn")]
        };

    public static ChatRequest Chat(BotContext ctx, IReadOnlyList<ChatLine>? recent = null, IReadOnlyList<ChatLine>? mentions = null, ContentPolicy? policy = null) =>
        TestContext.Chat(ctx, recent ?? [new ChatLine("Blue Kiwi", "who is the bot here?")], mentions, policy);

    public static AnswerRequest Answer(BotContext ctx, params string[] room) =>
        new(Family, "What ruins a picnic?", room, 80, ctx);
}
