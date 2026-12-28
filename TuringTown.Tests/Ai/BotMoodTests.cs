using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>The bots' moods: moved by what happens in the game, fading, and reaching the prompts.</summary>
public class BotMoodTests
{
    private DateTimeOffset _now = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);
    private BotMoods Moods() => new(() => _now);

    [Fact]
    public void A_bot_has_no_mood_until_something_happens_and_then_it_says_why()
    {
        BotMoods moods = Moods();
        Guid bot = Guid.NewGuid();
        Assert.Null(moods.Describe(bot));

        moods.Feel(bot, MoodEvent.Accused);
        string mood = Assert.IsType<string>(moods.Describe(bot));
        Assert.StartsWith("Mood for this line: prickly, because ", mood);
        Assert.Null(moods.Describe(Guid.NewGuid()));
    }

    [Fact]
    public void A_stronger_mood_is_not_replaced_by_a_weaker_one_until_it_fades()
    {
        BotMoods moods = Moods();
        Guid bot = Guid.NewGuid();
        moods.Feel(bot, MoodEvent.Accused);
        moods.Feel(bot, MoodEvent.CloseVote);
        Assert.Contains("prickly", moods.Describe(bot));

        _now += BotMoods.Lasts;
        Assert.Null(moods.Describe(bot));
        moods.Feel(bot, MoodEvent.CloseVote);
        Assert.Contains("wired", moods.Describe(bot));
        moods.Feel(bot, MoodEvent.Accused);
        Assert.Contains("prickly", moods.Describe(bot));
    }

    [Fact]
    public void A_mood_fades_after_a_couple_of_lines()
    {
        BotMoods moods = Moods();
        Guid bot = Guid.NewGuid();
        moods.Feel(bot, MoodEvent.AnswerLost);
        for (int i = 1; i < BotMoods.LinesItLasts; i++)
        {
            moods.Spoke(bot);
            Assert.NotNull(moods.Describe(bot));
        }
        moods.Spoke(bot);
        Assert.Null(moods.Describe(bot));
    }

    [Fact]
    public void Every_mood_word_written_as_a_label_is_stripped_from_a_bots_line()
    {
        GuardInput input = new("zqcanary123456", "You are a player.", "Red Apple", ["Blue Kiwi"], 200, [], []);
        foreach (string word in BotMoods.Words)
            Assert.Equal("wow ok then", BotOutputGuard.CheckChat($"{word}: wow ok then", input).Text);
    }

    [Fact]
    public async Task The_chat_prompt_carries_the_bots_mood_and_none_when_nothing_happened()
    {
        FakeLlmClient llm = new();
        FoundryBotAgent agent = AiKit.Agent(llm);
        BotContext ctx = AiKit.Ctx();

        await agent.NextChatMessageAsync(AiKit.Chat(ctx) with { Mood = "Mood for this line: stung, because someone pointed at you." }, default);
        await agent.NextChatMessageAsync(AiKit.Chat(ctx), default);

        string[] users = llm.Of("Chat").Select(c => c.User).ToArray();
        Assert.Contains("Mood for this line: stung, because someone pointed at you.", users[0]);
        // Not a random one: a bot that is suspicious in one line and upbeat in the next is nobody.
        Assert.DoesNotContain("Mood for this line", users[1]);
    }

    [Fact]
    public async Task A_bot_accused_by_name_answers_in_a_prickly_mood()
    {
        Harness h = new(humans: 2, o =>
        {
            o.BotMessagesPerRound = 2;
            o.LineupSeconds = 30;
            o.BotMentionIgnorePercent = 0;
        }, bots: 1);
        h.Agent.Chat = r => r.Mentions.Count > 0 ? "excuse me??" : null;
        await h.ToLineupAsync();
        PlayerSeat bot = h.Room.GetSeats().First(s => s.IsBot);

        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, $"@{bot.Alias} you sound like a bot"));
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Mentions.Count > 0); }, "the bot's answer");

        ChatRequest answer;
        lock (h.Agent.ChatRequests) answer = h.Agent.ChatRequests.First(r => r.Mentions.Count > 0);
        Assert.Contains("prickly", answer.Mood);
    }

    [Fact]
    public void A_mood_can_be_forgotten_by_what_caused_it()
    {
        BotMoods moods = Moods();
        Guid accused = Guid.NewGuid(), wired = Guid.NewGuid();
        moods.Feel(accused, MoodEvent.Accused);
        moods.Feel(wired, MoodEvent.CloseVote);

        moods.Forget(MoodEvent.Accused);

        Assert.Null(moods.Describe(accused));
        Assert.Contains("wired", moods.Describe(wired));
    }

    [Fact]
    public async Task An_accusation_is_forgotten_when_the_next_rounds_chat_opens()
    {
        // Accused in round 1, and the bot never says anything, so only the new chat can end the mood (it lasts 90 s).
        Harness h = new(humans: 2, o => o.BotMessagesPerRound = 2, bots: 1);
        await h.ToLineupAsync();
        PlayerSeat bot = h.Room.GetSeats().First(s => s.IsBot);
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, $"@{bot.Alias} you sound like a bot"));
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Mood?.Contains("prickly") == true); }, "a prickly turn");
        await h.ToLineupAsync(2);
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Context.Round == 2); }, "a chat turn in round 2");

        lock (h.Agent.ChatRequests)
            Assert.All(h.Agent.ChatRequests.Where(r => r.Context.Round == 2), r => Assert.DoesNotContain("prickly", r.Mood ?? ""));
    }

    [Fact]
    public async Task A_close_round_moves_one_bot_only()
    {
        Harness h = new(humans: 5, o => { o.BotMessagesPerRound = 1; o.TwoAiRoundPercent = 100; });
        await h.ToLineupAsync();
        await h.PickAsync(h.Humans[0], h.AiCards[0]);
        await h.PickAsync(h.Humans[1], h.CardOf(h.Humans[0]));
        await h.ToLineupAsync(2);
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Where(r => r.Context.Round == 2).Select(r => r.Context.BotAlias).Distinct().Count() == 2; },
            "both bots' chat turns in round 2");

        lock (h.Agent.ChatRequests)
            Assert.Single(h.Agent.ChatRequests.Where(r => r.Context.Round == 2 && r.Mood?.Contains("wired") == true).Select(r => r.Context.BotAlias).Distinct());
    }

    [Fact]
    public async Task A_round_decided_by_one_pick_leaves_a_bot_wired()
    {
        Harness h = new(humans: 3, o => o.BotMessagesPerRound = 1, bots: 1);
        await h.ToLineupAsync();
        await h.PickAsync(h.Humans[0], h.AiCards[0]);
        await h.PickAsync(h.Humans[1], h.CardOf(h.Humans[0]));
        await h.ToAsync(TuringTownStages.Writing, 2);
        await h.ToLineupAsync(2);
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Context.Round == 2); }, "a chat turn in round 2");

        lock (h.Agent.ChatRequests) Assert.Contains("wired", h.Agent.ChatRequests.First(r => r.Context.Round == 2).Mood);
    }

    [Fact]
    public async Task A_witty_bits_bot_reacts_to_its_own_result_once_the_tv_shows_it_and_not_before()
    {
        WittyHarness h = new(3, o =>
        {
            o.BotChatChancePercent = 100;
            o.BotChatMinDelayMs = 60000; // no chatter in the other stages
            o.BotChatMaxDelayMs = 60000;
            // Long enough that the fake clock, which runs ahead on a busy machine, does not end it before the bot reacts.
            o.MatchupResultSeconds = 120;
        });
        h.Agent.Chat = r => r.Moment == WittyChatMoment.Result ? "LETS GOOO" : null;
        await h.ToWritingAsync();
        await h.AnswerAllAsync((p, a) => $"{p.Alias} on {a.PromptId}");

        // Find a matchup a bot wrote for, and give every vote to the bot's answer.
        for (int step = 0; ; step++)
        {
            await h.ToAsync(WittyBitsStages.Matchup, 1, step);
            MatchupData m = h.Matchup;
            if (!m.Authors.Any(id => h.Seats.Any(s => s.Id == id && s.IsBot))) continue;
            string botAnswer = m.Answers.First(a => a.Text.StartsWith("robot joke")).Id;
            lock (h.Agent.ChatRequests) Assert.DoesNotContain(h.Agent.ChatRequests, r => r.Moment == WittyChatMoment.Result);
            foreach (Player voter in h.Humans.Where(p => !m.Authors.Contains(p.Id)))
                Assert.Null(await h.Engine.CastVoteAsync(voter.Id, botAnswer));
            break;
        }

        // (Two bots may share the matchup: the other one got no votes.)
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Outcome == MoodEvent.AnswerSwept); }, "the bot's reaction");
        WittyChatRequest asked;
        lock (h.Agent.ChatRequests) asked = h.Agent.ChatRequests.First(r => r.Outcome == MoodEvent.AnswerSwept);
        Assert.Equal(WittyBitsStages.MatchupResult, h.Stage);
        Assert.Equal(WittyChatMoment.Result, asked.Moment);
        Assert.Contains("won every vote", asked.Result);
        Assert.Contains("gloating", asked.Mood);
        await h.UntilAsync(() => h.ChatsSoFar().Any(c => c.Message.Text == "LETS GOOO" && c.Stage == WittyBitsStages.MatchupResult), "the reaction in the chat");
    }
}
