using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// What players are and are not allowed to do.
/// </summary>
public class RulesTests
{
    [Fact]
    public async Task Chat_is_closed_outside_the_lineup()
    {
        Harness h = new(humans: 2);

        // Still in the hook.
        Assert.Equal("Chat is closed right now.", await h.Engine.SendChatAsync(h.Humans[0].Id, "hello"));

        await h.ToLineupAsync();
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, "hello"));

        await h.ToAsync(TuringTownStages.Reveal, 1);
        Assert.Equal("Chat is closed right now.", await h.Engine.SendChatAsync(h.Humans[0].Id, "too late"));
    }

    [Fact]
    public async Task Chat_is_rate_limited_per_player()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();
        Guid a = h.Humans[0].Id, b = h.Humans[1].Id;

        Assert.Null(await h.Engine.SendChatAsync(a, "first"));
        Assert.Equal("Slow down a little.", await h.Engine.SendChatAsync(a, "second, too fast"));
        // Someone else is not affected.
        Assert.Null(await h.Engine.SendChatAsync(b, "hi"));

        h.Time.Advance(TimeSpan.FromMilliseconds(h.Options.ChatMinIntervalMs));
        Assert.Null(await h.Engine.SendChatAsync(a, "second, after waiting"));
    }

    [Fact]
    public async Task Chat_that_leaks_who_you_are_is_rejected_and_never_broadcast()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();
        Guid a = h.Humans[0].Id;

        string[] leaks = ["my name is Sam", "mail me sam@example.com", "call 555 123 4567", "see www.example.com"];
        foreach (string leak in leaks)
        {
            Assert.Contains(await h.Engine.SendChatAsync(a, leak), new string?[] { "No contact details or links, stay anonymous.", "No names, you are only your alias here." });
            h.Time.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.DoesNotContain(h.Messages, m => m.Kind == "chat");
    }

    [Fact]
    public async Task A_chat_line_shows_the_senders_alias_and_nothing_that_identifies_them()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();
        Player a = h.Humans[0];

        Assert.Null(await h.Engine.SendChatAsync(a.Id, "  hello    there  "));

        ChatMessage line = Assert.Single(h.Engine.GetTranscript());
        Assert.Equal("hello there", line.Text);
        Assert.Equal(a.Alias, line.Alias);
    }

    [Fact]
    public async Task Bots_chat_through_the_same_rules_and_show_up_like_players()
    {
        Harness h = new(humans: 2, o =>
        {
            o.BotMessagesPerRound = 2;
            o.ChatMaxLength = 20;
        });
        int calls = 0;
        h.Agent.Chat = _ => ++calls == 1 ? "my name is Bot" : calls == 2 ? "an ordinary line" : "this line is far longer than the limit allows";

        await h.ToLineupAsync();
        await h.UntilAsync(() => h.Engine.GetTranscript().Count >= 1, "a bot line");

        ChatMessage line = Assert.Single(h.Engine.GetTranscript());
        Assert.Equal("an ordinary line", line.Text);
        Assert.Contains(h.Room.GetRoster(), p => p.Id == line.PlayerId && p.Alias == line.Alias);
    }

    [Fact]
    public async Task Writing_rules_are_enforced()
    {
        Harness h = new(humans: 2);
        Guid a = h.Humans[0].Id;
        Assert.Equal("Writing time is over.", await h.Engine.SubmitAnswerAsync(a, "too early"));

        await h.StartAsync();
        Assert.Equal("Unknown player.", await h.Engine.SubmitAnswerAsync(h.BotId, "as the bot"));
        Assert.Equal("That answer is too long.", await h.Engine.SubmitAnswerAsync(a, new string('x', h.Options.AnswerMaxLength + 1)));
        foreach (string? bad in new[] { null, "", "   ", "call me Dave", "mail me sam@example.com" })
            Assert.NotNull(await h.Engine.SubmitAnswerAsync(a, bad));
        Assert.False(h.Engine.YourTurn(a, h.Room.StageSeq)!.Submitted);

        // It can be rewritten until the time is up; the last one counts.
        Assert.Null(await h.Engine.SubmitAnswerAsync(a, "  first   thought "));
        Assert.Equal(["first thought"], h.Engine.YourTurn(a, h.Room.StageSeq)!.Answers);
        Assert.Null(await h.Engine.SubmitAnswerAsync(a, "second thought"));
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "someone else's answer"));
        await h.ToAsync(TuringTownStages.Lineup, 1);
        Assert.Contains(h.Lineup.Cards, c => c.Text == "second thought");
        Assert.DoesNotContain(h.Lineup.Cards, c => c.Text == "first thought");
        Assert.Equal("Writing time is over.", await h.Engine.SubmitAnswerAsync(a, "too late"));
    }

    [Fact]
    public async Task Picking_rules_are_enforced()
    {
        Harness h = new(humans: 3);
        Player a = h.Humans[0];
        Func<Guid, IReadOnlyList<string?>?, Task<string?>>[] both = [h.Engine.PickAsync, h.Engine.LockInAsync];
        foreach (var act in both) Assert.Equal("Picking is over.", await act(a.Id, ["1"]));

        await h.ToLineupAsync();
        string ai = h.AiCards[0], other = h.CardOf(h.Humans[1])!;
        foreach (var act in both)
        {
            Assert.Equal("That one is yours. Pick another.", await act(a.Id, [ai, h.CardOf(a)]));
            foreach (string none in new[] { "", "9", h.BotId.ToString() })
                Assert.Equal("Pick one of the cards.", await act(a.Id, [ai, none]));
            Assert.Equal("Pick one of the cards.", await act(a.Id, null));
            // Bots cannot be impersonated: the hub only ever passes the caller's own player id.
            Assert.Equal("Unknown player.", await act(h.BotId, [other]));
        }

        // Marks can be changed and taken back, but there must be one to lock in.
        Assert.Null(await h.Engine.PickAsync(a.Id, [other, ai]));
        Assert.Null(await h.Engine.PickAsync(a.Id, []));
        Assert.Equal("Pick one of the cards.", await h.Engine.LockInAsync(a.Id, []));
        Assert.False(h.Engine.YourTurn(a.Id, h.Room.StageSeq)!.Submitted);

        // Locking in is final, and takes the cards it is sent with, each once.
        Assert.Null(await h.Engine.PickAsync(a.Id, [other]));
        await h.PickAsync(a, ai, ai);
        foreach (var act in both) Assert.Equal("You are already locked in.", await act(a.Id, [other]));
        Assert.Equal((true, 1), (h.Engine.YourTurn(a.Id, h.Room.StageSeq)!.Submitted, h.Engine.YourTurn(a.Id, h.Room.StageSeq)!.Choices!.Count));

        await h.PickAsync(h.Humans[1], ai, h.CardOf(h.Humans[2]));
        LineupRevealData reveal = await h.RevealAsync(1);
        Assert.Equal(3, reveal.Cards.Sum(c => c.Picks));
        Assert.Equal(2, reveal.Spotted);
        foreach (var act in both) Assert.Equal("Picking is over.", await act(a.Id, ["1"]));
    }

    [Fact]
    public async Task Nothing_is_taken_while_the_game_is_paused()
    {
        Harness h = new(humans: 2);
        await h.StartAsync();
        Assert.Null(await h.Engine.SetPausedAsync(true));
        Assert.Equal("The game is paused.", await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "hello"));
        Assert.Null(await h.Engine.SetPausedAsync(false));

        await h.ToLineupAsync();
        Assert.Null(await h.Engine.SetPausedAsync(true));
        Assert.Equal("The game is paused.", await h.Engine.LockInAsync(h.Humans[0].Id, h.AiCards));
        Assert.Equal("The game is paused.", await h.Engine.SendChatAsync(h.Humans[0].Id, "hello"));
    }

    /// <summary>A human cannot type during a pause, so a name that started to would be a bot's.</summary>
    [Fact]
    public async Task A_bot_whose_line_arrives_during_a_pause_does_not_start_typing()
    {
        Harness h = new(humans: 2, o => o.BotMessagesPerRound = 1);
        TaskCompletionSource<string?> thinking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Agent.ChatAsync = (_, _) => thinking.Task;
        await h.ToLineupAsync();
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Count > 0; }, "the bot asks for a line");
        Assert.Null(await h.Engine.SetPausedAsync(true));
        thinking.SetResult("an ordinary line");
        await h.SettleAsync();
        lock (h.TypingEvents) Assert.Empty(h.TypingEvents);

        Assert.Null(await h.Engine.SetPausedAsync(false));
        await h.UntilAsync(() => h.Engine.GetTranscript().Count == 1, "the line, once the game goes on");
    }

    [Fact]
    public async Task Chat_lines_carry_their_round_and_a_bot_reads_only_its_own_rounds()
    {
        Harness h = new(humans: 2, o => o.BotMessagesPerRound = 1);
        await h.ToLineupAsync(1);
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, "3 is so fake"));
        await h.ToLineupAsync(2);
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[1].Id, "this time its 1"));
        Assert.Equal([1, 2], h.Engine.GetTranscript().Select(m => m.Round));

        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Context.Round == 2 && r.Recent.Count > 0); }, "a request in round 2");
        lock (h.Agent.ChatRequests)
            Assert.All(h.Agent.ChatRequests.Where(r => r.Context.Round == 2), r => Assert.DoesNotContain(r.Recent, l => l.Text.Contains("fake")));
    }

    [Fact]
    public async Task Only_the_tutorial_stage_accepts_tutorial_calls()
    {
        Harness h = new(humans: 2);
        Assert.Null(await h.Engine.TutorialStepAsync(2));
        Assert.Equal(2, h.Room.State.Step);
        Assert.Equal("That tutorial step does not exist.", await h.Engine.TutorialStepAsync(-1));

        await h.ToLineupAsync();
        Assert.Equal("The tutorial is not running.", await h.Engine.TutorialStepAsync(3));
        Assert.Equal("The tutorial is not running.", h.Engine.TutorialDone());
        Assert.Equal("The game is not over yet.", h.Engine.EndResults());
    }

    // ---------------------------------------------------------------- @mentions

    [Fact]
    public async Task A_mention_is_an_at_sign_and_an_exact_alias_and_nothing_else_counts()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();
        Player a = h.Humans[0], b = h.Humans[1];
        PlayerSeat bot = h.Room.GetSeats().First(s => s.IsBot);

        // B by exact alias, the bot in lower case, plus yourself, a stranger and a name with no "@".
        string text = $"hey @{b.Alias} and @{bot.Alias.ToLowerInvariant()}, not @{a.Alias} or @Nobody Real or {b.Alias}";
        Assert.Null(await h.Engine.SendChatAsync(a.Id, text));

        ChatMessage message = Assert.Single(h.Engine.GetTranscript());
        Assert.Equal([b.Id, bot.Id], message.Mentions.OrderBy(id => id == bot.Id));
    }

    [Fact]
    public async Task A_message_without_mentions_has_an_empty_list()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();

        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, $"I wonder who {h.Humans[1].Alias} is"));

        Assert.Empty(Assert.Single(h.Engine.GetTranscript()).Mentions);
    }

    [Fact]
    public async Task Only_a_few_players_can_be_mentioned_in_one_message()
    {
        Harness h = new(humans: 4);
        await h.ToLineupAsync();

        string everyone = string.Join(" ", h.Room.GetSeats().Where(s => s.Id != h.Humans[0].Id).Select(s => $"@{s.Alias}"));
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, everyone));

        Assert.Equal(h.Options.MaxMentionsPerMessage, Assert.Single(h.Engine.GetTranscript()).Mentions.Count);
    }

    [Fact]
    public async Task A_bot_that_is_mentioned_answers_soon_without_waiting_for_its_turn()
    {
        // Its normal turn is 10 minutes away, so only the mention can make it speak.
        Harness h = new(humans: 2, o =>
        {
            o.BotMessagesPerRound = 2;
            o.BotChatMinDelayMs = 600_000;
            o.BotChatMaxDelayMs = 600_000;
        }, bots: 1);
        ChatRequest? seen = null;
        h.Agent.Chat = request =>
        {
            if (request.Mentions.Count == 0) return null;
            seen = request;
            return $"@{request.Mentions[0].Alias} I hear you";
        };

        await h.ToLineupAsync();
        Player a = h.Humans[0];
        PlayerSeat bot = h.Room.GetSeats().First(s => s.IsBot);

        Assert.Null(await h.Engine.SendChatAsync(a.Id, $"@{bot.Alias} are you real?"));
        await h.UntilAsync(() => h.Engine.GetTranscript().Count >= 2, "the bot's answer");

        ChatMessage answer = h.Engine.GetTranscript()[1];
        Assert.Equal(bot.Id, answer.PlayerId);
        Assert.Equal([a.Id], answer.Mentions);

        // What the bot was shown: the line that mentioned it, and everyone else by alias only (no roles).
        Assert.NotNull(seen);
        Assert.Equal(a.Alias, seen.Mentions[0].Alias);
        Assert.Equal(h.Room.GetSeats().Where(s => s.Id != bot.Id).Select(s => s.Alias).Order(), seen.Context.OtherPlayers.Order());
        Assert.DoesNotContain(bot.Alias, seen.Context.OtherPlayers);
    }

    // ---------------------------------------------------------------- chat filter

    [Theory]
    [InlineData("hello there", ChatCheck.Ok)]
    [InlineData("what names do you like?", ChatCheck.Ok)]
    [InlineData("@Red Apple what do you think?", ChatCheck.Ok)]
    [InlineData("I have 3 cats and 2 dogs", ChatCheck.Ok)]
    [InlineData("", ChatCheck.Empty)]
    [InlineData("   ", ChatCheck.Empty)]
    [InlineData("my real name is Alex", ChatCheck.IntroducesName)]
    [InlineData("call me Dave", ChatCheck.IntroducesName)]
    [InlineData("I'm called Pat", ChatCheck.IntroducesName)]
    [InlineData("write to jo.bloggs+game@mail.co.uk", ChatCheck.ContactInfo)]
    [InlineData("my number is 07700 900 123", ChatCheck.ContactInfo)]
    [InlineData("visit https://example.com/me", ChatCheck.ContactInfo)]
    [InlineData("find me on example.gg", ChatCheck.ContactInfo)]
    public void The_chat_filter_catches_the_obvious_leaks(string text, ChatCheck expected) =>
        Assert.Equal(expected, ChatFilter.Check(text, 200, out _));

    [Fact]
    public void The_chat_filter_enforces_the_length_limit_and_tidies_whitespace()
    {
        Assert.Equal(ChatCheck.TooLong, ChatFilter.Check(new string('a', 11), 10, out _));
        Assert.Equal(ChatCheck.Ok, ChatFilter.Check("a\tb\n c", 10, out string cleaned));
        Assert.Equal("ab c", cleaned);
    }
}
