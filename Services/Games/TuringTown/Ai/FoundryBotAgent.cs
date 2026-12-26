using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <summary>
/// A bot player backed by a language model. It builds the prompts from the templates and the <see cref="BotContext"/> it is
/// given (which holds no role for any other player), calls <see cref="ILlmClient"/>, and checks everything that comes
/// back before the engine sees it. It is wrapped in <see cref="FallbackBotAgent"/>, so a failure never stalls the game.
/// </summary>
public sealed class FoundryBotAgent(
    ILlmClient llm,
    BotPrompts prompts,
    IOptions<AiOptions> options,
    ILogger<FoundryBotAgent> logger) : IBotAgent
{
    private AiCalls Calls => options.Value.Calls;

    // ---------------------------------------------------------------- the card

    public async Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct)
    {
        BotContext ctx = request.Context;
        // No personality, mood or game night here: they push a card towards wit, and a plain one is what passes.
        Dictionary<string, string> values = Common(ctx);
        values["prompt"] = PromptJson.Serialize(request.Prompt);
        values["write_like"] = PromptJson.Serialize(request.WriteLike is null ? null : PromptText.Sanitize(request.WriteLike, request.MaxLength));
        values["refused"] = PromptJson.Serialize(request.Refused.Select(a => PromptText.Sanitize(a, request.MaxLength)));
        values["room_answers"] = PromptJson.Serialize(request.RoomAnswers.Select(a => PromptText.Sanitize(a, request.MaxLength)));
        values["own_answers"] = PromptJson.Serialize(ctx.OwnAnswers.Select(a => new { prompt = a.Prompt, answer = a.Text }));
        values["target_length"] = CardLength(request).ToString();
        values["max_length"] = request.MaxLength.ToString();
        string user = prompts.Render("answer-task", values);

        string system = SystemPrompt(ctx, request.Policy);
        LlmResult result = await llm.CompleteAsync(Calls.Request(TuringTownAiCalls.Answer, system, user,
            LlmJsonSchema.Of("answer", AgentJson.Object(("answer", AgentJson.String()))), Scope(ctx)), ct);

        string answer = PromptText.NormalizeDashes(PromptText.Sanitize(AgentJson.Parse(result.Text).GetProperty("answer").GetString(), 300))
            .Trim().Trim('"').Trim();
        if (answer.Length == 0) return null;
        if (!BotOutputGuard.IsBad(answer, PromptCanary.For(ctx.Key.GameId), system)) return FitToRoom(answer, request.RoomAnswers);

        AiMetrics.GuardRejects.Add(1, new KeyValuePair<string, object?>("reason", "answer"));
        return null;
    }

    /// <summary>
    /// How long a card should be: as long as the answer it is written like (so not every card is the row's middle one),
    /// else the typical one written so far, or how long the room usually writes.
    /// </summary>
    internal static int CardLength(AnswerRequest request)
    {
        int typical = request.WriteLike is { Length: > 0 } like ? like.Length
            : request.RoomAnswers.Count > 0 ? StyleProfile.Typical(request.RoomAnswers.Select(a => a.Length))
            : request.Context.Style.MedianLength;
        return Math.Min(typical <= 0 ? UnknownCardLength : Math.Max(typical, MinCardLength), request.MaxLength);
    }

    private const int UnknownCardLength = 25;
    private const int MinCardLength = 4;

    /// <summary>
    /// Types a card the way the whole row is typed: no closing full stop when nobody else has one, no capitals when nobody
    /// uses any, a capital first when everybody has one. Only where the others all agree (two or more of them), so a mixed
    /// row leaves the card as it is.
    /// </summary>
    internal static string FitToRoom(string card, IReadOnlyList<string> room)
    {
        string[] others = room.Where(a => a.Length > 0).ToArray();
        if (others.Length < 2) return card;

        if (card.EndsWith('.') && !card.EndsWith("..", StringComparison.Ordinal) && card.Length > 1 && !others.Any(a => a.EndsWith('.')))
            card = card[..^1].TrimEnd();
        if (!others.Any(a => a.Any(char.IsUpper))) return card.ToLowerInvariant();
        return card.Length > 0 && others.All(a => char.IsUpper(a[0])) ? char.ToUpperInvariant(card[0]) + card[1..] : card;
    }

    // ---------------------------------------------------------------- chat

    public async Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct)
    {
        BotContext ctx = request.Context;
        string system = $"{SystemPrompt(ctx, request.Policy)}\n\n{prompts.Get("bot-chat").Text}";
        Dictionary<string, string> values = Common(ctx);
        values["personality"] = PromptJson.Serialize(BotPersonality.For(ctx.Key).Description);
        values["style"] = PromptJson.Serialize(ctx.Style);
        // The game night as the room has seen it (its highlights quote players, so it is JSON like the rest).
        values["night"] = PromptJson.Night(ctx.Night);
        values["prompt"] = PromptJson.Serialize(request.Prompt);
        values["cards"] = PromptJson.Serialize(request.Cards.Select(c => new { number = c.Id, text = PromptText.Sanitize(c.Text, 200) }));
        values["own_card"] = PromptJson.Serialize(request.OwnCardId);
        values["players"] = PromptJson.Serialize(ctx.OtherPlayers);
        values["own_lines"] = PromptJson.Serialize(ctx.OwnLines.Select(l => l.Text));
        values["chat"] = PromptJson.Lines(request.Recent);
        values["mentions"] = PromptJson.Lines(request.Mentions);
        values["max_length"] = ctx.ChatMaxLength.ToString();
        values["target_length"] = TargetLength(request.Recent, ctx).ToString();
        values["mood"] = request.Mood ?? "";
        values["since"] = SinceLastLine(request);
        values["idea"] = SmallTalkIdea(request, prompts.RandomSmallTalk(), Random.Shared.Next(100));
        string user = prompts.Render("chat-task", values);

        LlmResult result = await llm.CompleteAsync(
            Calls.Request(TuringTownAiCalls.Chat, system, user, null, Scope(ctx)), ct);

        LineupCard own = request.Cards.FirstOrDefault(c => c.Id == request.OwnCardId);
        GuardResult guarded = BotOutputGuard.CheckChat(result.Text, new GuardInput(
            PromptCanary.For(ctx.Key.GameId), system, ctx.BotAlias, ctx.OtherPlayers, ctx.ChatMaxLength, ctx.OwnLines, request.Recent)
        {
            OwnCard = own.Id is null ? null : new OwnCard(own.Id, own.Text)
        });

        if (guarded.Rejected is not null) logger.LogDebug("A bot's chat line was thrown away: {Reason}", guarded.Rejected);
        return guarded.Text;
    }

    // ---------------------------------------------------------------- shared prompt pieces

    /// <summary>
    /// The system prompt: the same for every call of a game (apart from the tone), so the model can cache it. A chat call
    /// adds the chat's rules (bot-chat.md) after it; a card does without them, since they ask for opinions and personality.
    /// </summary>
    private string SystemPrompt(BotContext ctx, ContentPolicy policy) =>
        prompts.Render("bot-system", new Dictionary<string, string>
        {
            ["canary"] = PromptCanary.For(ctx.Key.GameId),
            ["tone"] = prompts.Tone(policy)
        });

    /// <summary>
    /// The pieces both task prompts share. Anything a player typed is JSON-quoted, so it cannot close a tag or start a line.
    /// </summary>
    private static Dictionary<string, string> Common(BotContext ctx) => new()
    {
        ["alias"] = ctx.BotAlias,
        ["round"] = ctx.Round.ToString(),
        ["history"] = PromptJson.Serialize(ctx.History.Select(h => new
        {
            round = h.Round,
            prompt = h.Prompt,
            cards = h.Cards.Select(c => new { text = PromptText.Sanitize(c.Text, 200), picks = c.Picks, wasAi = c.WasAi })
        }))
    };

    /// <summary>Among people writing "lol" and "idk" a bot is still asked for a few words, not for three characters.</summary>
    internal const int MinTargetLength = 12;

    /// <summary>
    /// How long a line should be: the typical line by anyone else in the recent chat (or on the cards, before anyone has talked),
    /// never over the game's limit. A bot that writes twice as much as the people around it is a tell.
    /// </summary>
    internal static int TargetLength(IReadOnlyList<ChatLine> recent, BotContext ctx)
    {
        int[] others = recent.Where(l => !l.Alias.Equals(ctx.BotAlias, StringComparison.OrdinalIgnoreCase)).Select(l => l.Text.Length).ToArray();
        int typical = others.Length >= 3 ? StyleProfile.Typical(others) : ctx.Style.MedianLength;
        return typical <= 0 ? ctx.ChatMaxLength : Math.Clamp(typical, MinTargetLength, ctx.ChatMaxLength);
    }

    /// <summary>How often a bot that is not being spoken to gets a small-talk idea.</summary>
    internal const int SmallTalkPercent = 10;

    /// <summary>
    /// Now and then a random small-talk idea for the chat prompt, as an <c>&lt;idea&gt;</c> line, otherwise empty. Never when
    /// somebody spoke to the bot, and never in a chat nobody has opened: there the cards are the talk.
    /// </summary>
    internal static string SmallTalkIdea(ChatRequest request, string idea, int roll) =>
        request.Recent.Count == 0 || request.Mentions.Count > 0 || roll >= SmallTalkPercent
            ? ""
            : $"<idea>{PromptJson.Serialize(idea)}</idea>";

    /// <summary>
    /// A note when the bot spoke last and nobody has written since. A bot's turn comes round on a timer whether or not
    /// anyone spoke, and given a turn the model tends to say something anyway, often a second defence.
    /// </summary>
    internal static string SinceLastLine(ChatRequest request) =>
        request.Recent.Count > 0 && request.Recent[^1].Alias.Equals(request.Context.BotAlias, StringComparison.OrdinalIgnoreCase)
            ? "Nobody has written anything since your last line. Usually reply SKIP. Only write if you have a new thought, never a second defence or a repeat of your last point."
            : "";

    private static string Scope(BotContext ctx) => ctx.Key.GameId.ToString("N");
}
