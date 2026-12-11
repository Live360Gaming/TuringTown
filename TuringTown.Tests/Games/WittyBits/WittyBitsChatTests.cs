using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

public class WittyBitsChatTests
{
    /// <summary>Bots that always speak, soon, and not after the stage's first few seconds.</summary>
    private static void Chatty(WittyBitsOptions o)
    {
        o.BotChatChancePercent = 100;
        o.BotChatMinDelayMs = 2000;
        o.BotChatMaxDelayMs = 2000;
        o.BotChatReplyMinDelayMs = 500;
        o.BotChatReplyMaxDelayMs = 500;
    }

    private static Guid[] BotIds(WittyHarness h) => h.Seats.Where(s => s.IsBot).Select(s => s.Id).ToArray();

    [Fact]
    public async Task Players_can_chat_while_writing_and_the_line_reaches_the_room_and_the_transcript()
    {
        WittyHarness h = new(3);
        await h.ToAsync(WittyBitsStages.Tutorial);
        Assert.Equal("Chat is closed right now.", await h.Engine.SendChatAsync(h.Humans[0].Id, "too early"));

        Assert.Null(h.Engine.TutorialDone());
        await h.ToAsync(WittyBitsStages.Writing, 1);
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, "these prompts are hard"));

        (string stage, ChatMessage message) = Assert.Single(h.ChatsSoFar());
        Assert.Equal(WittyBitsStages.Writing, stage);
        Assert.Equal(h.Humans[0].Id, message.PlayerId);
        Assert.Equal("these prompts are hard", message.Text);
        Assert.Equal("these prompts are hard", Assert.Single(h.Engine.GetTranscript()).Text);

        // The same rules as Turing Town's chat: no spamming, nothing a filter refuses.
        Assert.Equal("Slow down a little.", await h.Engine.SendChatAsync(h.Humans[0].Id, "again"));
    }

    [Fact]
    public async Task Bots_chat_while_writing_and_while_a_matchup_is_on()
    {
        WittyHarness h = new(3, Chatty);
        h.Agent.Chat = r => r.Moment == WittyChatMoment.Writing ? "ok this is hard" : "haha both good";
        await h.ToWritingAsync();

        Guid[] bots = BotIds(h);
        await h.UntilAsync(() => h.ChatsSoFar().Any(c => bots.Contains(c.Message.PlayerId) && c.Stage == WittyBitsStages.Writing), "a bot line while writing");

        await h.AnswerAllAsync((p, a) => $"{p.Alias} on {a.PromptId}");
        await h.ToAsync(WittyBitsStages.Matchup, 1, 0);
        await h.UntilAsync(() => h.ChatsSoFar().Any(c => bots.Contains(c.Message.PlayerId) && c.Stage == WittyBitsStages.Matchup), "a bot line in a matchup");

        // The bot is shown the prompt and the answers on the TV, never who wrote them.
        WittyChatRequest asked;
        lock (h.Agent.ChatRequests) asked = h.Agent.ChatRequests.Last(r => r.Moment == WittyChatMoment.Matchup);
        Assert.Equal([h.Matchup.Prompt], asked.Prompts);
        Assert.NotEmpty(asked.Answers);
    }

    [Fact]
    public async Task After_its_first_line_a_bot_waits_for_a_human_before_it_speaks_again()
    {
        WittyHarness h = new(3, o =>
        {
            Chatty(o);
            o.BotChatLinesPerStage = 3;
            o.WritingSeconds = 60;
        });
        int n = 0;
        h.Agent.Chat = _ => $"line {Interlocked.Increment(ref n)}";
        await h.ToWritingAsync();

        Guid bot = BotIds(h)[0];
        int BotLines() => h.ChatsSoFar().Count(c => c.Message.PlayerId == bot);
        await h.UntilAsync(() => BotLines() == 1, "the bot's first line");

        // Twenty quiet seconds: the bot does not fill the silence on its own.
        DateTimeOffset until = h.Time.GetUtcNow().AddSeconds(20);
        await h.UntilAsync(() => h.Time.GetUtcNow() >= until, "twenty seconds");
        Assert.Equal(1, BotLines());

        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, "anyone done yet"));
        await h.UntilAsync(() => BotLines() == 2, "the bot's reply");
    }

    [Fact]
    public async Task A_bot_never_posts_its_own_answer_in_the_chat()
    {
        WittyHarness h = new(3, Chatty);
        h.Agent.Write = _ => "a goose in a tuxedo";
        h.Agent.Chat = _ => "lol mine is a goose in a tuxedo";
        await h.ToWritingAsync();

        // Long enough for every bot to have answered and tried to speak.
        DateTimeOffset until = h.Time.GetUtcNow().AddSeconds(15);
        await h.UntilAsync(() => h.Time.GetUtcNow() >= until, "fifteen seconds");
        Assert.NotEmpty(h.Agent.ChatRequests);
        Guid[] bots = BotIds(h);
        Assert.DoesNotContain(h.ChatsSoFar(), c => bots.Contains(c.Message.PlayerId));
    }

    [Fact]
    public async Task In_its_own_matchup_a_bot_does_not_claim_an_answer()
    {
        WittyHarness h = new(3, Chatty);
        h.Agent.Chat = r => r.OwnMatchup ? "mine is clearly better" : null;
        await h.ToWritingAsync();
        await h.AnswerAllAsync((p, a) => $"{p.Alias} on {a.PromptId}");

        Guid[] bots = BotIds(h);
        // Through every matchup of the round; the bots are in some of them.
        await h.ToAsync(WittyBitsStages.Writing, 2);
        Assert.Contains(h.Agent.ChatRequests.ToArray(), r => r.OwnMatchup);
        Assert.DoesNotContain(h.ChatsSoFar(), c => bots.Contains(c.Message.PlayerId));
    }
}
