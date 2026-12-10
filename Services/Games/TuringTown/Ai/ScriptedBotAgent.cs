using System.Text.RegularExpressions;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// An offline bot with no model behind it. It is the default agent for development and CI, and the fallback when the
/// real AI times out or fails, so a game can never stall waiting for it.
///
/// It tries hard not to be predictable: every bot has its own <see cref="BotVoice"/>, picks what to say by intent
/// (react, ask, accuse with a reason, defend, joke) from large pools, brings up its own form answers, never repeats
/// one of its recent lines, and votes the way a person tends to (with the room, against whoever accused it). Its dice
/// are <paramref name="random"/> (the app's real ones by default), so a test can make it repeatable.
/// </summary>
public sealed partial class ScriptedBotAgent(IRandomSource? random = null) : IBotAgent
{
    private readonly IRandomSource _random = random ?? CryptoRandomSource.Instance;

    // ---------------------------------------------------------------- answering the form

    public Task<IReadOnlyList<OnboardingAnswer>> AnswerOnboardingAsync(OnboardingAnswerRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OnboardingAnswer>>(request.Questions
            .Select(q => ScriptedAnswer(q, request.HumanAnswers, request.Context.Key.BotId, _random))
            .ToArray());

    /// <summary>
    /// A valid answer to one question. A choice is drawn from what the humans picked (so it looks like theirs), or at
    /// random when nobody has answered yet. A text answer comes from a list for that question (or a generic one), about
    /// as long as the humans' and typed in the bot's voice, and never a copy of a human's. Also the engine's replacement
    /// for an agent answer that fails validation.
    /// </summary>
    public static OnboardingAnswer ScriptedAnswer(OnboardingQuestion question, IReadOnlyList<OnboardingAnswer> humanAnswers, Guid? botId = null,
        IRandomSource? random = null)
    {
        random ??= CryptoRandomSource.Instance;
        if (question.Kind == QuestionKind.Text)
            return new OnboardingAnswer(question.Id, ScriptedText(question, humanAnswers, botId ?? Guid.NewGuid(), random), []);

        List<string[]> humanPicks = humanAnswers
            .Where(a => a.QuestionId == question.Id && a.OptionIds is { Count: > 0 })
            .Select(a => a.OptionIds!.ToArray())
            .ToList();

        // How many to pick: about what the humans did, within the allowed range.
        int count = question.MaxSelect;
        if (question.Kind == QuestionKind.MultiChoice)
        {
            count = humanPicks.Count > 0
                ? humanPicks.Select(p => p.Length).Order().ElementAt(humanPicks.Count / 2)
                : random.Next(question.MinSelect, question.MaxSelect + 1);
            count = Math.Clamp(count, question.MinSelect, question.MaxSelect);
        }

        // Prefer options at least one human picked (a pick is drawn from the humans' own distribution), then anything else.
        List<string> chosen = [];
        string[] pool = humanPicks.SelectMany(p => p).Where(id => question.Options.Any(o => o.Id == id)).ToArray();
        while (chosen.Count < count && pool.Length > 0 && pool.Any(id => !chosen.Contains(id)))
        {
            string id = random.Pick(pool);
            if (!chosen.Contains(id)) chosen.Add(id);
        }

        foreach (QuestionOption option in random.Shuffled(question.Options))
        {
            if (chosen.Count >= count) break;
            if (!chosen.Contains(option.Id)) chosen.Add(option.Id);
        }

        return new OnboardingAnswer(question.Id, "", question.Options.Where(o => chosen.Contains(o.Id)).Select(o => o.Id).ToArray());
    }

    private static string ScriptedText(OnboardingQuestion question, IReadOnlyList<OnboardingAnswer> humanAnswers, Guid botId, IRandomSource random)
    {
        string[] allHuman = humanAnswers.Select(a => a.Text ?? "").Where(t => t.Trim().Length > 0).ToArray();
        string[] forThis = humanAnswers.Where(a => a.QuestionId == question.Id).Select(a => a.Text ?? "").Where(t => t.Trim().Length > 0).ToArray();

        string[] pool = BuiltInQuestions.TextAnswers(question.Text)
            ?? Games.QuickFirePrompts.All.FirstOrDefault(p => p.Text == question.Text)?.Answers
            ?? BuiltInQuestions.GenericAnswers;
        // Never the same words as a human: if both came up in chat, the twin would stand out.
        string[] fresh = pool.Where(p => !Games.OnboardingAnswerValidator.IsNearCopy(p, forThis)).ToArray();
        if (fresh.Length > 0) pool = fresh;

        // About as long as the humans wrote: of two random picks, keep the one closer to their typical length.
        int typical = forThis.Length > 0 ? forThis.Select(t => t.Length).Order().ElementAt(forThis.Length / 2) : 0;
        BotVoice voice = BotVoice.For(botId, allHuman);
        string result = "";
        for (int attempt = 0; attempt < 6; attempt++)
        {
            string answer = random.Pick(pool);
            if (typical > 0)
            {
                string other = random.Pick(pool);
                if (Math.Abs(other.Length - typical) < Math.Abs(answer.Length - typical)) answer = other;
            }

            // Checked again once typed in the bot's voice, which may have changed a word or two.
            result = voice.Apply(answer, random, chat: false);
            if (!Games.OnboardingAnswerValidator.IsNearCopy(result, forThis)) break;
        }
        return result;
    }

    // ---------------------------------------------------------------- chat

    [GeneratedRegex(@"\b(bot|bots|ai|robot|sus|suspicious|lying|liar|fake|sketchy|vote|voting|trust|weird|scripted)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Accusing { get; }

    private static readonly string[] FamilyChat =
    [
        "ok this is harder than I thought", "I genuinely have no idea who it is", "everyone sounds normal so far which is scary",
        "someone here is way too calm", "this round feels different", "i keep changing my mind", "someone is typing way too fast",
        "can we all agree to not vote me", "I need more chat before I decide", "nobody is acting weird yet and I hate it",
        "this is the most suspicious group ever", "whoever it is is good", "i was so sure last round",
        "alright who is being too perfect", "my brain is not braining today", "I trust like two people here", "the quiet ones worry me a bit",
        "this is fun but stressful", "someone said something earlier that stuck with me", "I feel like we are missing something obvious",
        "ok im paying attention now", "everyone is too normal", "hmm",
    ];

    /// <summary>What a relaxed person says while a chat is warming up: anything but detective work.</summary>
    private static readonly string[] SmallTalk =
    [
        "ok my phone is on 4 percent so if I vanish thats why", "im so hungry rn", "I am bad at this kind of game, just warning everyone",
        "that timer is way too short", "who picked these names lol", "cereal before milk, discuss", "honestly just here for the snacks",
        "is anyone else lying on the couch for this", "pineapple on pizza is fine and I wont take questions", "ok I just got comfy",
        "this music slaps tbh", "my brain is half asleep", "hi everyone", "already chaotic and nobody has said anything",
        "whoever named me deserves a raise", "I had way too much coffee today", "best game night snack, go",
    ];

    private static readonly string[] MatureChat =
    [
        "ok that was kinda unhinged", "bro what", "nah thats shady", "I dont trust any of you", "this is chaos and I love it",
        "someone is lying through their teeth", "who raised you people", "absolutely not",
    ];

    private static readonly string[] Reactions =
    [
        "lol", "hmm", "wait really", "huh", "haha", "ok", "interesting", "hold on", "wait what",
    ];

    private static readonly string[] Defences =
    [
        "me? I literally just got here", "nope wrong person", "why me lol", "I have been typing like a normal person",
        "thats a reach", "if I was the bot I would be quieter", "ok but what about you", "I said that because I meant it",
        "you are deflecting", "bold accusation with zero proof", "ask me anything, I will prove it",
    ];

    private static readonly string[] MentionReplies =
    [
        "not sure what you mean", "why are you asking me", "haha wait what", "I dunno, you tell me",
        "wait what did I miss", "can you explain", "not sure honestly",
    ];

    private static readonly string[] AccuseReasons =
    [
        "people are pointing at you, whats your side", "others seem suspicious of you, what do you think",
        "youre getting accused a lot, anything to say",
    ];

    private static readonly string[] OwnAnswerLines =
    [
        "I put {0} and I stand by it", "yes I said {0}, fight me", "{0} was my answer and its correct",
        "people are sleeping on {0}", "for the record I said {0}",
    ];

    public Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct)
    {
        BotContext ctx = request.Context;
        BotVoice voice = BotVoice.For(ctx.Key.BotId, ctx.Style);
        IRandomSource rng = _random;

        HashSet<string> recentlySaid = new(ctx.OwnLines.Select(l => Normal(l.Text)).Concat(request.Recent.Select(l => Normal(l.Text))));

        // Spoken to: answer the most recent person. Several tries, so a fresh line is found.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            (string? mention, string? body) = request.Mentions.Count > 0
                ? ReplyToMention(request, rng)
                : attempt == 0 && rng.Next(100) < voice.QuietPercent
                    ? (null, null)
                    : FreeLine(request, voice, rng);

            if (body is null)
            {
                if (request.Mentions.Count == 0 && attempt == 0) return Task.FromResult<string?>(null);
                continue;
            }

            string text = voice.Apply(body, rng);
            string line = mention is null ? text : $"@{mention} {text}";
            if (line.Length > ctx.ChatMaxLength) line = line[..ctx.ChatMaxLength].TrimEnd();
            if (recentlySaid.Contains(Normal(line)) || recentlySaid.Contains(Normal(body))) continue;
            return Task.FromResult<string?>(line);
        }

        return Task.FromResult<string?>(null);
    }

    private static (string? Mention, string? Body) ReplyToMention(ChatRequest request, IRandomSource rng)
    {
        ChatLine said = request.Mentions[^1];
        BotContext ctx = request.Context;
        (string? Mention, string? Body) result = ReplyBody(request, said, ctx, rng);
        // Not every reply starts with an @mention: people often just answer.
        return rng.Next(100) < 70 ? result : (null, result.Body);
    }

    private static (string? Mention, string? Body) ReplyBody(ChatRequest request, ChatLine said, BotContext ctx, IRandomSource rng)
    {
        string[] others = request.OtherPlayers.Where(p => p != said.Alias).ToArray();

        if (Accusing.IsMatch(said.Text))
        {
            string[] defences = rng.Next(100) < 70 ? BotPersonality.For(ctx.Key).Defences : Defences;
            string defence = Pick(defences, rng).TrimEnd('?');
            // Now and then, point at someone else instead of just defending.
            if (others.Length > 0 && rng.Next(100) < 35)
                return (said.Alias, $"{defence}. what about @{others[rng.Next(others.Length)]} though");
            return (said.Alias, defence);
        }

        if (said.Text.Contains('?') && ctx.Persona.Count > 0)
        {
            PersonaAnswer[] matching = ctx.Persona.Where(p => QuestionMatches(said.Text, p.Question)).ToArray();
            if (matching.Length > 0)
            {
                PersonaAnswer p = matching[rng.Next(matching.Length)];
                string? mine = p.Kind == QuestionKind.Text ? p.Text : p.ChosenOptions.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(mine)) return (said.Alias, string.Format(Pick(OwnAnswerLines, rng), Quote(mine, p.Kind, rng)));
            }
            return (said.Alias, Pick(MentionReplies, rng));
        }

        return (said.Alias, Pick(MentionReplies, rng));
    }

    private static bool QuestionMatches(string message, string question)
    {
        string[] words = Regex.Matches(question.ToLowerInvariant(), @"\b[a-z]{5,}\b")
            .Select(m => m.Value).Where(w => w is not ("which" or "what" or "think" or "about" or "would" or "these" or "there")).ToArray();
        return words.Any(w => Regex.IsMatch(message, $@"\b{Regex.Escape(w)}\b", RegexOptions.IgnoreCase));
    }

    internal static (string? Mention, string? Body) FreeLine(ChatRequest request, BotVoice voice, IRandomSource rng)
    {
        BotContext ctx = request.Context;
        // ChatLine is a struct: cast first, or "none" would come back as an empty line instead of null.
        ChatLine? last = request.Recent
            .Where(l => !l.Alias.Equals(request.BotAlias, StringComparison.OrdinalIgnoreCase))
            .Select(l => (ChatLine?)l)
            .LastOrDefault();
        string[] pool = request.Policy.FamilyFriendly ? FamilyChat : [.. FamilyChat, .. MatureChat];

        int roll = rng.Next(100);

        // Bring up its own form answer. Answers are private, so a bot can only ever talk about its own.
        if (roll < 15)
        {
            string? mine = OwnAnswer(ctx, rng);
            if (mine is not null) return (null, string.Format(Pick(OwnAnswerLines, rng), mine));
        }

        // The chat is just warming up: small talk, like a person, not "who is the bot". Later, now and then too.
        int fromOthers = request.Recent.Count(l => !l.Alias.Equals(request.BotAlias, StringComparison.OrdinalIgnoreCase));
        if (fromOthers < 3 ? roll < 80 : roll < 23)
        {
            string[] openers = rng.Next(100) < 70 ? BotPersonality.For(ctx.Key).Openers : SmallTalk;
            return (null, Pick(openers, rng));
        }

        // React to the last thing someone said.
        if (roll < 55 && last is { } line)
            return (null, line.Text.Contains('?') ? "not sure what you mean" : Pick(Reactions, rng));

        // Accuse someone, with a reason. Leans towards whoever the room is already looking at.
        if (roll < 55 + voice.MentionPercent)
        {
            string[] accused = request.OtherPlayers.Where(p => request.Recent.Any(l =>
                !l.Alias.Equals(p, StringComparison.OrdinalIgnoreCase) && Mentions(l.Text, p) && Accusing.IsMatch(l.Text))).ToArray();
            if (accused.Length > 0) return (accused[rng.Next(accused.Length)], Pick(AccuseReasons, rng));
        }

        return (null, Pick(pool, rng));
    }

    /// <summary>A short piece of an answer to quote: one picked option, or the first few words of a text answer.</summary>
    private static string Quote(string answer, QuestionKind kind, IRandomSource rng)
    {
        if (kind != QuestionKind.Text)
        {
            string[] options = answer.Split(", ");
            return options[rng.Next(options.Length)].ToLowerInvariant();
        }

        string[] words = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Take(5)).TrimEnd('.', ',', '!').ToLowerInvariant();
    }

    private static string? OwnAnswer(BotContext ctx, IRandomSource rng)
    {
        PersonaAnswer[] mine = ctx.Persona
            .Where(p => p.Kind == QuestionKind.Text ? !string.IsNullOrWhiteSpace(p.Text) : p.ChosenOptions.Count > 0)
            .ToArray();
        if (mine.Length == 0) return null;

        PersonaAnswer p = mine[rng.Next(mine.Length)];
        return p.Kind == QuestionKind.Text
            ? Quote(p.Text!, QuestionKind.Text, rng)
            : p.ChosenOptions[rng.Next(p.ChosenOptions.Count)].ToLowerInvariant();
    }

    // ---------------------------------------------------------------- votes

    public Task EndRoundAsync(RoundEndRequest request, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Goes with the room, with chance: each candidate's suspicion is how much the others have accused or mentioned them,
    /// and <see cref="VoteChoice"/> draws the vote. Whether someone accused this bot does not count: humans do the accusing,
    /// so voting back at an accuser would pick out the humans.
    /// </summary>
    public Task<Guid?> CastVoteAsync(VoteRequest request, CancellationToken ct)
    {
        if (request.Candidates.Count == 0) return Task.FromResult<Guid?>(null);

        double[] suspicion = request.Candidates.Select(c =>
        {
            double heat = Heat(c.Alias, request.Recent, request.BotAlias);
            return heat / (heat + 2);
        }).ToArray();

        return Task.FromResult<Guid?>(request.Candidates[VoteChoice.Pick(suspicion, _random.NextDouble())].Id);
    }

    /// <summary>How much the room has been talking about <paramref name="alias"/>: 2 per accusing mention, 1 per other mention.</summary>
    internal static double Heat(string alias, IReadOnlyList<ChatLine> recent, string botAlias) =>
        recent
            .Where(l => !l.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase) && !l.Alias.Equals(botAlias, StringComparison.OrdinalIgnoreCase))
            .Where(l => Mentions(l.Text, alias))
            .Sum(l => Accusing.IsMatch(l.Text) ? 2.0 : 1.0);

    private static bool Mentions(string text, string alias) => text.Contains("@" + alias, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- helpers

    private static string Normal(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());


    private static string Pick(string[] pool, IRandomSource rng) => pool[rng.Next(pool.Length)];
}
