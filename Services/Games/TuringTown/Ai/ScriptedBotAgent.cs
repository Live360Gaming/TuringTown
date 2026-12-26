using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// An offline bot with no model behind it: the default agent for development and CI. (When the real AI fails, the engine
/// takes only its cards, from <see cref="TownPrompts.ScriptedAnswer"/>.)
///
/// Every bot has its own <see cref="BotVoice"/>, picks what to say by intent (react, doubt a card, defend itself, small
/// talk) from pools, never repeats a recent line, and never names its own card. Its dice are <paramref name="random"/>
/// (the app's real ones by default), so a test can make it repeatable.
/// </summary>
public sealed class ScriptedBotAgent(IRandomSource? random = null) : IBotAgent
{
    private readonly IRandomSource _random = random ?? CryptoRandomSource.Instance;

    public Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct) =>
        Task.FromResult<string?>(TownPrompts.ScriptedAnswer(request.Prompt, request.RoomAnswers, request.Context.Key.BotId, _random));

    // ---------------------------------------------------------------- chat

    private static readonly string[] FamilyChat =
    [
        "ok this is harder than I thought", "I genuinely have no idea", "these all sound normal which is scary",
        "i keep changing my mind", "nobody is getting my points this round", "whoever it is is good", "i was so sure last round",
        "I feel like we are missing something obvious", "ok im paying attention now",
        "half of you write so weird anyway", "who wrote that lol", "hmm",
    ];

    private static readonly string[] MatureChat =
    [
        "ok that was kinda unhinged", "bro what", "nah thats shady", "I dont trust any of you", "this is chaos and I love it",
        "someone is lying through their teeth", "who raised you people", "absolutely not",
    ];

    /// <summary>What a relaxed person says about nothing in particular.</summary>
    private static readonly string[] SmallTalk =
    [
        "im so hungry rn", "that timer is way too short", "who picked these names lol", "honestly just here for the snacks",
        "my brain is half asleep", "I had way too much coffee today",
    ];

    private static readonly string[] Reactions = ["lol", "hmm", "wait really", "huh", "haha", "interesting", "hold on", "wait what"];

    /// <summary>Doubts about somebody else's card; {0} is its number.</summary>
    private static readonly string[] CardDoubts =
    [
        "{0}?", "maybe {0}", "i keep looking at {0}", "{0} i think", "leaning {0}", "its {0} or im lost", "going {0}",
        "something about {0} is off",
    ];

    private static readonly string[] CardLikes = ["{0} is fine leave it alone", "{0} made me laugh", "{0} gets it"];

    private static readonly string[] Defences =
    [
        "nope wrong person", "why me lol", "thats a reach", "ok but what about you", "you are deflecting",
        "based on what",
    ];

    private static readonly string[] Dodges = ["not telling", "lol no", "why", "guess", "cant say", "after the reveal", "haha no"];

    public Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct)
    {
        BotContext ctx = request.Context;
        BotVoice voice = BotVoice.For(ctx.Key.BotId, ctx.Style);
        HashSet<string> recentlySaid = new(ctx.OwnLines.Select(l => Normal(l.Text)).Concat(request.Recent.Select(l => Normal(l.Text))));

        bool spokenTo = request.Mentions.Count > 0;
        if (!spokenTo && _random.Next(100) < voice.QuietPercent) return Task.FromResult<string?>(null);

        // Several tries, so a fresh line is found.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            string body = spokenTo ? Reply(request.Mentions[^1], ctx) : FreeLine(request);
            string line = voice.Apply(body, _random);
            // Not every reply starts with an @mention: people often just answer.
            if (spokenTo && _random.Next(100) < 70) line = $"@{request.Mentions[^1].Alias} {line}";
            if (line.Length > ctx.ChatMaxLength) line = line[..ctx.ChatMaxLength].TrimEnd();
            if (recentlySaid.Contains(Normal(line)) || recentlySaid.Contains(Normal(body))) continue;
            return Task.FromResult<string?>(line);
        }

        return Task.FromResult<string?>(null);
    }

    private string Reply(ChatLine said, BotContext ctx) =>
        BotMoods.IsAccusation(said.Text)
            ? _random.Pick(_random.Next(100) < 60 ? BotPersonality.For(ctx.Key).Defences : Defences)
            : _random.Pick(Dodges);

    private string FreeLine(ChatRequest request)
    {
        int roll = _random.Next(100);
        string[] others = request.Cards.Where(c => c.Id != request.OwnCardId).Select(c => c.Id).ToArray();
        if (others.Length > 0 && roll < 55) return string.Format(_random.Pick(CardDoubts), _random.Pick(others));
        if (others.Length > 0 && roll < 65) return string.Format(_random.Pick(CardLikes), _random.Pick(others));
        if (roll < 75 && request.Recent.Count > 0) return _random.Pick(Reactions);
        if (roll < 82) return _random.Pick(SmallTalk);
        return _random.Pick(request.Policy.FamilyFriendly ? FamilyChat : [.. FamilyChat, .. MatureChat]);
    }

    private static string Normal(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
