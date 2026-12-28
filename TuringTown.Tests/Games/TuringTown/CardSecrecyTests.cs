using System.Text.Json;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// Who wrote a card is the game's secret until Results: no broadcast links a card to a player or marks a bot, and a phone
/// is told its own card alone. Also what makes a bot's card pass: never a copy, always there.
/// </summary>
public class CardSecrecyTests
{
    // ---------------------------------------------------------------- the secret

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Nothing_before_the_results_links_a_card_to_a_player(int humans)
    {
        Harness h = new(humans, o => o.BotMessagesPerRound = 1);
        h.Agent.Chat = _ => "no idea honestly";
        await h.FinishAsync(h.SpotAsync);

        Harness.Sent[] before;
        lock (h.Messages) before = h.Messages.TakeWhile(m => m.StageAtSend != TuringTownStages.Results).ToArray();
        Harness.Sent[] states = before.Where(m => m.Kind == "state").ToArray();
        Assert.Contains(states, m => m.Json.Contains("\"cards\""));

        PlayerSeat[] seats = h.Room.GetSeats().ToArray();
        // A state names no player at all: not by id, not by alias.
        foreach (Harness.Sent state in states)
            Assert.All(seats, s =>
            {
                Assert.DoesNotContain(s.Id.ToString(), state.Json);
                Assert.DoesNotContain(s.Alias, state.Json);
            });

        // While people are picking, nothing says that any card is an AI's, or how many are.
        Assert.All(states.Where(m => m.StageAtSend != TuringTownStages.Reveal), m =>
        {
            Assert.DoesNotContain("wasAi", m.Json);
            Assert.DoesNotContain("aiCards", m.Json, StringComparison.OrdinalIgnoreCase);
        });

        // And no card text goes out next to a player (the roster, the chat, progress).
        string[] cards = h.Results().Rounds.SelectMany(r => r.Cards).Select(c => c.Text).ToArray();
        Assert.All(before.Where(m => m.Kind != "state"), m => Assert.All(cards, c => Assert.DoesNotContain(JsonEncodedText.Encode(c).ToString(), m.Json)));
        Assert.DoesNotContain(h.States.TakeWhile(s => s.Stage != TuringTownStages.Results), s => s.Data is ResultsData);
    }

    [Fact]
    public async Task A_phone_is_told_its_own_card_and_nobody_elses()
    {
        Harness h = new(humans: 3);
        await h.StartAsync();
        await h.WriteAsync(i => $"written by number {i}");
        await h.ToAsync(TuringTownStages.Lineup, 1);
        await h.UntilAsync(() => { lock (h.YourTurns) return h.YourTurns.Count == 3; }, "every phone's own card");

        lock (h.YourTurns)
        {
            for (int i = 0; i < 3; i++)
            {
                YourTurn yours = Assert.Single(h.YourTurns, y => y.PlayerId == h.Humans[i].Id).Yours;
                Assert.Equal(h.Room.StageSeq, yours.StageSeq);
                Assert.False(yours.Submitted);
                Assert.Equal($"written by number {i}", h.Lineup.Cards.Single(c => c.Id == yours.Answers![0]).Text);
            }
            Assert.DoesNotContain(h.YourTurns, y => h.BotIds.Contains(y.PlayerId));
        }

        // A phone that comes back is told again, with its pick.
        string pick = h.AiCards[0];
        Assert.Null(await h.Engine.PickAsync(h.Humans[0].Id, [pick]));
        YourTurn again = h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!;
        Assert.False(again.Submitted);
        Assert.Equal([pick], again.Choices);
        await h.SpotAsync();
        Assert.True(h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!.Submitted);
        await h.RevealAsync(1);
        Assert.Equal([pick], h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!.Choices);
    }

    [Fact]
    public async Task The_order_of_the_cards_says_nothing_about_who_wrote_them()
    {
        // Over a few games each author should turn up in more than one place.
        HashSet<string> botPlaces = [], firstPlaces = [];
        for (int i = 0; i < 12; i++)
        {
            Harness h = new(humans: 3, o => o.Rounds = 1);
            await h.ToLineupAsync();
            Assert.Equal(["1", "2", "3", "4"], h.Lineup.Cards.Select(c => c.Id));
            botPlaces.Add(h.AiCards.Single());
            firstPlaces.Add(h.CardOf(h.Humans[0])!);
            h.Engine.Cancel();
        }
        Assert.True(botPlaces.Count > 1);
        Assert.True(firstPlaces.Count > 1);
    }

    /// <summary>Bots count like everyone else, and a total never says how many of the seats have a person behind them.</summary>
    [Fact]
    public async Task Progress_counts_every_seat()
    {
        Harness h = new(humans: 5);
        await h.ToLineupAsync();
        await h.SpotAsync();
        await h.RevealAsync(1);

        JsonElement[] progress;
        lock (h.Messages) progress = h.Messages.Where(m => m.Kind == "progress").Select(m => JsonDocument.Parse(m.Json).RootElement).ToArray();
        Assert.NotEmpty(progress);
        Assert.All(progress, p => Assert.Equal(7, p.GetProperty("total").GetInt32()));
        Assert.Contains(progress, p => p.GetProperty("done").GetInt32() == 7);
    }

    // ---------------------------------------------------------------- the bot's card

    [Fact]
    public async Task A_bot_card_that_copies_a_human_is_replaced()
    {
        Harness h = new(humans: 2);
        h.Agent.Answer = r => r.RoomAnswers.FirstOrDefault() ?? "tacos forever";
        await h.ToLineupAsync();

        string card = h.Lineup.Cards.Single(c => h.AiCards.Contains(c.Id)).Text;
        Assert.False(NearCopy.IsNearCopy(card, h.Lineup.Cards.Where(c => !h.AiCards.Contains(c.Id)).Select(c => c.Text)));
    }

    [Fact]
    public async Task A_human_who_later_writes_the_bots_answer_makes_the_bot_change_it()
    {
        // The bot answers after half the room; the last human then writes the very same thing.
        Harness h = new(humans: 2, bots: 1);
        h.Agent.Answer = _ => "a very soggy sandwich";
        await h.StartAsync();
        // The offline host plays the built-in prompts, which have hand-written answers to fall back on.
        Assert.True(TownPrompts.Knows(((TownWritingData)h.Room.State.Data!).Prompt));
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "tacos forever"));
        await h.UntilAsync(() => h.Room.Snapshot().Progress?.Done == 2, "the bot's card");
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "A very soggy sandwich!"));
        await h.ToAsync(TuringTownStages.Lineup);

        Assert.Single(h.Lineup.Cards, c => NearCopy.IsNearCopy(c.Text, ["a very soggy sandwich"]));
    }

    /// <summary>A host whose prompts have no built-in answers, as the AI's never have.</summary>
    private sealed class UnknownPrompts : IShowHost
    {
        public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(Enumerable.Range(1, request.Count).Select(i => $"What ruins picnic number {i}?").ToArray());

        public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task On_a_prompt_with_no_built_in_answers_a_bot_keeps_the_card_a_human_matched()
    {
        // The only other card would be "idk", which is easier to pick than one of two twins.
        Harness h = new(humans: 2, host: new UnknownPrompts(), bots: 1);
        h.Agent.Answer = _ => "a very soggy sandwich";
        await h.StartAsync();
        Assert.False(TownPrompts.Knows(((TownWritingData)h.Room.State.Data!).Prompt));
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "tacos forever"));
        await h.UntilAsync(() => h.Room.Snapshot().Progress?.Done == 2, "the bot's card");
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "A very soggy sandwich!"));
        await h.ToAsync(TuringTownStages.Lineup);

        Assert.Equal("a very soggy sandwich", h.Lineup.Cards.Single(c => h.AiCards.Contains(c.Id)).Text);
    }

    [Fact]
    public async Task Bots_write_one_after_another_and_the_second_sees_the_firsts_card_unmarked()
    {
        Harness h = new(humans: 5, o => o.TwoAiRoundPercent = 100);
        int n = 0;
        h.Agent.Answer = _ => $"robot idea {(char)('a' + Interlocked.Increment(ref n))}";
        await h.ToLineupAsync();

        AnswerRequest[] requests;
        lock (h.Agent.AnswerRequests) requests = h.Agent.AnswerRequests.ToArray();
        Assert.DoesNotContain(requests[0].RoomAnswers, a => a.StartsWith("robot idea"));
        // Among the others' answers, with nothing that tells it from a human's.
        AnswerRequest second = requests.First(r => r.Context.BotAlias != requests[0].Context.BotAlias);
        Assert.Contains("robot idea b", second.RoomAnswers);
        // Each takes the form of a human answer, and not the same one.
        Assert.All(requests, r => Assert.DoesNotContain("robot idea", r.WriteLike));
        Assert.All(requests, r => Assert.Contains(r.WriteLike, r.RoomAnswers));
        Assert.NotEqual(requests[0].WriteLike, second.WriteLike);
    }

    /// <summary>The first card asked for never comes; every later one does.</summary>
    private sealed class HangsOnce : IBotAgent
    {
        private int _calls;

        public async Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) > 1) return "the other bot made it";
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }

        public Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task A_bot_that_hangs_does_not_cost_the_other_one_its_card()
    {
        // Too few humans answer, so both bots start as late as they may.
        Harness h = new(humans: 5, o => { o.WritingSeconds = 40; o.TwoAiRoundPercent = 100; o.BotAnswerLatestMs = 14000; }, agent: new HangsOnce());
        await h.StartAsync();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "tacos forever"));
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "a very long nap"));
        await h.ToAsync(TuringTownStages.Lineup);

        Assert.Equal(4, h.Lineup.Cards.Count);
        Assert.Contains(h.Lineup.Cards, c => c.Text == "the other bot made it");
    }

    [Fact]
    public async Task A_refused_card_is_handed_back_as_refused_and_not_as_somebody_elses()
    {
        Harness h = new(humans: 2);
        h.Agent.Answer = r => r.Refused.Count == 0 ? "tacos forever" : "wet bread";
        await h.ToLineupAsync();

        lock (h.Agent.AnswerRequests)
        {
            Assert.Equal(2, h.Agent.AnswerRequests.Count);
            Assert.Equal(["tacos forever"], h.Agent.AnswerRequests[1].Refused);
            Assert.Single(h.Agent.AnswerRequests[1].RoomAnswers, a => a == "tacos forever");
            Assert.Equal(h.Agent.AnswerRequests[0].WriteLike, h.Agent.AnswerRequests[1].WriteLike);
        }
        Assert.Contains(h.Lineup.Cards, c => c.Text == "wet bread");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mail me at bot@example.com")]
    public async Task A_bot_that_gives_nothing_usable_still_has_a_card(string? answer)
    {
        Harness h = new(humans: 2);
        h.Agent.Answer = _ => answer;
        await h.ToLineupAsync();

        string card = h.Lineup.Cards.Single(c => h.AiCards.Contains(c.Id)).Text;
        Assert.False(string.IsNullOrWhiteSpace(card));
        Assert.NotEqual(answer, card);
    }

    [Fact]
    public async Task A_bot_waits_for_half_the_room_and_sees_its_answers_with_no_names()
    {
        Harness h = new(humans: 4, o => o.WritingSeconds = 60);
        await h.StartAsync();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "tacos forever"));
        await h.SettleAsync();
        lock (h.Agent.AnswerRequests) Assert.Empty(h.Agent.AnswerRequests);

        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "a very long nap"));
        await h.UntilAsync(() => { lock (h.Agent.AnswerRequests) return h.Agent.AnswerRequests.Count == 1; }, "the bot's turn to write");
        lock (h.Agent.AnswerRequests)
        {
            AnswerRequest request = h.Agent.AnswerRequests[0];
            Assert.Equal(["a very long nap", "tacos forever"], request.RoomAnswers.Order());
            string json = JsonSerializer.Serialize(request);
            Assert.All(h.Humans, p => Assert.DoesNotContain(p.Id.ToString(), json));
        }
    }

    [Fact]
    public async Task A_bot_answers_near_the_end_even_when_nobody_else_has()
    {
        Harness h = new(humans: 2, o => { o.WritingSeconds = 40; o.BotAnswerLatestMs = 14000; });
        await h.StartAsync();
        DateTimeOffset start = h.Time.GetUtcNow();
        await h.UntilAsync(() => { lock (h.Agent.AnswerRequests) return h.Agent.AnswerRequests.Count > 0; }, "the bot's turn to write");
        Assert.InRange((h.Time.GetUtcNow() - start).TotalSeconds, 25, 36);
    }

    [Theory]
    [InlineData("Cold pizza is the best", "cold pizza is the best!!", true)]
    [InlineData("cold pizza is the best breakfast", "Cold pizza is the best", true)]
    [InlineData("pizza", "Pizza.", true)]
    [InlineData("pizza", "pizza and tacos", false)]
    [InlineData("tacos are underrated honestly", "Cold pizza is the best", false)]
    [InlineData("", "anything", false)]
    public void Near_copies_are_spotted(string bot, string human, bool copy) =>
        Assert.Equal(copy, NearCopy.IsNearCopy(bot, [human]));
}
