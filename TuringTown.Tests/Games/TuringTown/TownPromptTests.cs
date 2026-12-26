using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>The built-in prompts and the offline bot that answers them and chats about the cards.</summary>
public class TownPromptTests
{
    // ---------------------------------------------------------------- the prompts

    [Fact]
    public void The_built_in_prompts_are_enough_for_a_game_and_pass_their_own_checks()
    {
        foreach (ContentPolicy policy in new[] { AiKit.Family, AiKit.Mature })
        {
            string[] prompts = TownPrompts.Shuffled(policy);
            Assert.True(prompts.Length >= 3 * new TuringTownOptions().Rounds);
            Assert.Equal(prompts.Length, prompts.Distinct().Count());
            Assert.All(prompts, p => Assert.Null(TownPrompts.Problem(p)));
        }
    }

    [Fact]
    public void A_family_room_never_gets_a_mature_prompt()
    {
        string[] family = TownPrompts.Shuffled(AiKit.Family);
        string[] mature = TownPrompts.Shuffled(AiKit.Mature).Except(family).ToArray();
        Assert.NotEmpty(mature);
        Assert.All(family, p => Assert.DoesNotMatch(@"(?i)\b(ass|piss\w*|crap|damn|hell|swear)\b", p));
    }

    [Theory]
    [InlineData("What is your name?")]
    [InlineData("How old are you?")]
    [InlineData("Where do you live?")]
    [InlineData("What is your email?")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_prompt_that_asks_who_you_are_or_says_nothing_is_refused(string? prompt) => Assert.NotNull(TownPrompts.Problem(prompt));

    [Fact]
    public void A_prompt_that_does_not_fit_the_screen_is_refused()
    {
        Assert.Null(TownPrompts.Problem(new string('x', TownPrompts.MaxLength)));
        Assert.NotNull(TownPrompts.Problem(new string('x', TownPrompts.MaxLength + 1)));
    }

    // ---------------------------------------------------------------- the scripted card

    [Fact]
    public void Every_scripted_answer_fits_a_card_and_passes_the_same_filter_as_a_players()
    {
        int max = new TuringTownOptions().AnswerMaxLength;
        foreach (string prompt in TownPrompts.Shuffled(AiKit.Mature).Append("A prompt nobody wrote answers for?"))
            for (int i = 0; i < 15; i++)
                Assert.Equal(ChatCheck.Ok, ChatFilter.Check(TownPrompts.ScriptedAnswer(prompt, [], Guid.NewGuid()), max, out _));
    }

    [Fact]
    public void A_scripted_answer_never_copies_a_human()
    {
        string prompt = TownPrompts.Shuffled(AiKit.Family)[0];
        for (int i = 0; i < 50; i++)
        {
            // A human who happened to write one of the bot's own lines.
            string first = TownPrompts.ScriptedAnswer(prompt, [], Guid.NewGuid());
            Assert.False(NearCopy.IsNearCopy(TownPrompts.ScriptedAnswer(prompt, [first], Guid.NewGuid()), [first]));
        }
    }

    [Fact]
    public void Only_a_built_in_prompt_has_scripted_answers_that_really_answer_it()
    {
        Assert.All(TownPrompts.Shuffled(AiKit.Mature), p => Assert.True(TownPrompts.Knows(p)));
        Assert.False(TownPrompts.Knows("What odd thing do you do when nobody is about?"));
    }

    [Fact]
    public void The_built_in_prompts_last_several_games_and_no_answer_comes_back_under_another_prompt()
    {
        Assert.True(TownPrompts.Shuffled(AiKit.Family).Length >= 30);
        Assert.All(TownPrompts.All, p => Assert.True(p.Answers.Length >= 5, p.Text));

        string[] answers = TownPrompts.All.SelectMany(p => p.Answers).ToArray();
        for (int i = 0; i < answers.Length; i++)
            Assert.False(NearCopy.IsNearCopy(answers[i], answers.Skip(i + 1)), answers[i]);
    }

    // ---------------------------------------------------------------- the scripted chat

    [Fact]
    public async Task Scripted_chat_does_not_repeat_its_own_recent_lines()
    {
        ScriptedBotAgent agent = new();
        BotContext ctx = TestContext.For("Red Apple");
        List<string> said = [];
        for (int i = 0; i < 60; i++)
        {
            BotContext now = ctx with { OwnLines = said.TakeLast(6).Select(t => new ChatLine("Red Apple", t)).ToArray() };
            if (await agent.NextChatMessageAsync(TestContext.Chat(now), default) is not { } line) continue;
            Assert.DoesNotContain(line, said.TakeLast(6));
            said.Add(line);
        }

        // And it does not sound like one fixed script.
        Assert.True(said.Distinct().Count() >= 20, $"only {said.Distinct().Count()} different lines");
    }

    [Fact]
    public async Task Scripted_chat_points_at_other_cards_and_never_names_its_own()
    {
        ScriptedBotAgent agent = new();
        List<string> said = [];
        for (int i = 0; i < 300; i++)
            if (await agent.NextChatMessageAsync(TestContext.Chat(TestContext.For("Red Apple")), default) is { } line) said.Add(line);

        Assert.Contains(said, l => l.Contains('1') || l.Contains('3'));
        Assert.DoesNotContain(said, l => l.Contains('2'));
    }

    [Fact]
    public async Task A_scripted_bot_that_is_spoken_to_always_answers()
    {
        ChatLine accusation = new("Blue Kiwi", "@Red Apple you are the bot");
        for (int i = 0; i < 30; i++)
            Assert.False(string.IsNullOrWhiteSpace(await new ScriptedBotAgent().NextChatMessageAsync(
                TestContext.Chat(TestContext.For("Red Apple"), [accusation], [accusation]), default)));
    }
}
