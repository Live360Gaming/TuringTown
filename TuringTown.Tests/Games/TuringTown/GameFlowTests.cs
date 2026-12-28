using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>The loop: hook, then four times write, pick and reveal, then the results.</summary>
public class GameFlowTests
{
    private static string[] Stages(Harness h)
    {
        lock (h.States) return h.States.Where(s => s.GameId == TuringTownModule.Id).Select(s => $"{s.Stage} {s.Round}").Distinct().ToArray();
    }

    [Fact]
    public async Task Stages_run_in_order_and_the_last_rounds_are_worth_more()
    {
        Harness h = new(humans: 3);
        await h.FinishAsync(h.SpotAsync);

        Assert.Equal(
            ["Writing 1", "Lineup 1", "Reveal 1", "Writing 2", "Lineup 2", "Reveal 2", "Writing 3", "Lineup 3", "Reveal 3", "Writing 4", "Lineup 4", "Reveal 4", "Results 0"],
            Stages(h).Where(s => !s.StartsWith("Tutorial")));
        lock (h.States)
        {
            Assert.Equal([250, 250, 500, 750], h.States.Select(s => s.Data).OfType<TownWritingData>().Select(d => d.Value).ToArray());
            Assert.Equal([250, 500, 750, null], h.States.Select(s => s.Data).OfType<LineupRevealData>().Select(d => d.NextValue).ToArray());
            Assert.Equal([1, 2, 3, 4], h.States.Select(s => s.Data).OfType<TownWritingData>().Select(d => d.Round).ToArray());
            // No prompt twice in a game.
            string[] prompts = h.States.Select(s => s.Data).OfType<TownWritingData>().Select(d => d.Prompt).ToArray();
            Assert.Equal(prompts.Length, prompts.Distinct().Count());
        }
    }

    [Fact]
    public async Task Every_timed_stage_carries_a_deadline()
    {
        Harness h = new(humans: 2);
        await h.FinishAsync(h.SpotAsync);
        lock (h.States)
            Assert.All(h.States.Where(s => s.GameId == TuringTownModule.Id && s.Stage != TuringTownStages.Tutorial), s => Assert.NotNull(s.EndsAtUtcMs));
    }

    [Fact]
    public async Task The_hook_ends_by_itself_if_the_host_never_finishes_it()
    {
        Harness h = new(humans: 2);
        await h.ToAsync(TuringTownStages.Writing, 1);
    }

    /// <summary>The chat opens in the second round, so the first one teaches only the picking.</summary>
    [Fact]
    public async Task The_chat_opens_in_the_second_round()
    {
        Harness h = new(humans: 2, o => o.ChatFromRound = new TuringTownOptions().ChatFromRound);

        await h.ToLineupAsync(1);
        Assert.False(h.Lineup.Chat);
        Assert.Equal("Chat is closed right now.", await h.Engine.SendChatAsync(h.Humans[0].Id, "hello"));

        await h.ToLineupAsync(2);
        Assert.True(h.Lineup.Chat);
        Assert.Null(await h.Engine.SendChatAsync(h.Humans[0].Id, "hello"));
    }

    [Fact]
    public async Task Writing_and_picking_end_early_once_every_human_is_done()
    {
        Harness h = new(humans: 3, o =>
        {
            o.WritingSeconds = o.LineupSeconds = 600;
            o.BotPickMinDelayMs = o.BotPickMaxDelayMs = 60_000;
        });
        await h.StartAsync();
        DateTimeOffset before = h.Time.GetUtcNow();
        await h.WriteAsync();
        await h.ToAsync(TuringTownStages.Lineup);
        await h.SpotAsync();
        await h.ToAsync(TuringTownStages.Reveal);

        Assert.True((h.Time.GetUtcNow() - before).TotalSeconds < 60);
    }

    /// <summary>A chat does not hold the room up: when everyone has locked in there is nothing left to talk about.</summary>
    [Fact]
    public async Task A_lineup_with_a_chat_ends_as_soon_as_every_human_has_locked_in()
    {
        Harness h = new(humans: 2, o => o.LineupSeconds = 600);
        await h.ToLineupAsync();
        Assert.True(h.Lineup.Chat);
        DateTimeOffset before = h.Time.GetUtcNow();

        // Marking cards is not being done.
        foreach (Player p in h.Humans) Assert.Null(await h.Engine.PickAsync(p.Id, h.AiCards));
        await h.UntilAsync(() => (h.Time.GetUtcNow() - before).TotalSeconds > 60, "a minute of marks alone");
        Assert.Equal(TuringTownStages.Lineup, h.Stage);

        await h.SpotAsync();
        before = h.Time.GetUtcNow();
        await h.ToAsync(TuringTownStages.Reveal);
        Assert.True((h.Time.GetUtcNow() - before).TotalSeconds < 10);
    }

    [Fact]
    public async Task A_player_who_left_is_not_waited_for_and_did_not_miss()
    {
        Harness h = new(humans: 3, o => o.LineupSeconds = 600);
        await h.ToLineupAsync();
        Player left = h.Humans[2];
        string ai = h.AiCards[0];
        await h.PickAsync(h.Humans[0], ai);
        await h.PickAsync(h.Humans[1], ai);
        Assert.True(h.Room.SetDisconnected(left.Id, "conn-2"));
        await h.Engine.NotifyPresenceChangedAsync();

        LineupRevealData reveal = await h.RevealAsync(1);
        Assert.Equal((2, 2), (reveal.Spotted, reveal.Players));
        Assert.Equal(0, h.Engine.Points.Ai);
    }

    /// <summary>A locked phone or a refresh: the others are done, but the player is back within the grace.</summary>
    [Fact]
    public async Task A_player_who_drops_and_comes_back_still_gets_their_time_to_pick()
    {
        Harness h = new(humans: 3, o => o.LineupSeconds = 600);
        await h.ToLineupAsync();
        DateTimeOffset opened = h.Time.GetUtcNow();
        string ai = h.AiCards[0];
        await h.PickAsync(h.Humans[0], ai);
        await h.PickAsync(h.Humans[1], ai);
        Assert.True(h.Room.SetDisconnected(h.Humans[2].Id, "conn-2"));
        await h.Engine.NotifyPresenceChangedAsync();
        await h.UntilAsync(() => (h.Time.GetUtcNow() - opened).TotalSeconds > 2, "2 s in");
        h.Room.SetConnected(h.Humans[2].Id, "conn-2b");
        await h.Engine.NotifyPresenceChangedAsync();

        await h.UntilAsync(() => (h.Time.GetUtcNow() - opened).TotalSeconds > 60, "well past the grace");
        Assert.Equal(TuringTownStages.Lineup, h.Stage);
        await h.PickAsync(h.Humans[2], ai);
        Assert.Equal(3, (await h.RevealAsync(1)).Spotted);
    }

    [Fact]
    public async Task A_refresh_by_the_last_writer_does_not_end_the_writing()
    {
        Harness h = new(humans: 2, o => o.WritingSeconds = 600);
        await h.StartAsync();
        DateTimeOffset started = h.Time.GetUtcNow();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "tacos forever"));
        Assert.True(h.Room.SetDisconnected(h.Humans[1].Id, "conn-1"));
        await h.Engine.NotifyPresenceChangedAsync();
        await h.UntilAsync(() => (h.Time.GetUtcNow() - started).TotalSeconds > 2, "2 s in");
        h.Room.SetConnected(h.Humans[1].Id, "conn-1b");
        await h.Engine.NotifyPresenceChangedAsync();

        await h.UntilAsync(() => (h.Time.GetUtcNow() - started).TotalSeconds > 60, "well past the grace");
        Assert.Equal(TuringTownStages.Writing, h.Stage);
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "my old bike"));
        await h.ToAsync(TuringTownStages.Lineup, 1);
    }

    [Fact]
    public async Task The_humans_win_when_the_last_round_accuses_the_ai()
    {
        Harness h = new(humans: 3);
        await h.FinishAsync(h.SpotAsync);

        ResultsData results = h.Results();
        Assert.Equal("Humans", results.Winner);
        // Everyone found the AI in all four rounds: 250 + 250 + 500 + 750 each, and nothing for the AI.
        Assert.All(h.Humans, p => Assert.Equal(1750, h.Engine.Points.Seats[p.Id]));
        Assert.Equal(0, h.Engine.Points.Ai);
    }

    [Fact]
    public async Task The_ai_wins_when_the_last_round_accuses_a_human()
    {
        Harness h = new(humans: 3);
        await h.FinishAsync(() => h.FrameAsync(h.Humans[0]));

        Assert.Equal("Bots", h.Results().Winner);
        LineupRevealData last;
        lock (h.States) last = h.States.Select(s => s.Data).OfType<LineupRevealData>().Last();
        Assert.True(last.Final);
        Assert.False(last.Cards.Single(c => c.Id == last.Accused).WasAi);
        // The framed player spotted the AI every round. Being picked by the other two paid nothing.
        Assert.Equal(1750, h.Engine.Points.Seats[h.Humans[0].Id]);
    }

    [Fact]
    public async Task Only_the_last_round_accuses_anyone()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync();
        await h.SpotAsync();
        LineupRevealData reveal = await h.RevealAsync(1);
        Assert.False(reveal.Final);
        Assert.Null(reveal.Accused);
    }

    [Fact]
    public async Task The_humans_win_a_last_round_the_ai_is_tied_in()
    {
        // Two humans, so the last round's picks split one and one.
        Harness h = new(humans: 2);
        Player a = h.Humans[0], b = h.Humans[1];
        await h.ToLineupAsync(h.Options.Rounds);
        await h.PickAsync(a, h.AiCards[0]);
        await h.PickAsync(b, h.CardOf(a));
        await h.ToAsync(TuringTownStages.Results);
        await h.SettleAsync();

        Assert.Equal("Humans", h.Results().Winner);
    }

    [Fact]
    public async Task The_ai_wins_a_last_round_only_humans_are_tied_in()
    {
        Harness h = new(humans: 2);
        Player a = h.Humans[0], b = h.Humans[1];
        await h.ToLineupAsync(h.Options.Rounds, h.SpotAsync);
        await h.PickAsync(a, h.CardOf(b));
        await h.PickAsync(b, h.CardOf(a));
        await h.ToAsync(TuringTownStages.Results);
        await h.SettleAsync();

        Assert.Equal("Bots", h.Results().Winner);
    }

    [Fact]
    public async Task In_rounds_with_one_ai_card_the_bots_take_turns_writing()
    {
        Harness h = new(humans: 2);
        await h.FinishAsync(h.SpotAsync);

        Assert.All(h.Results().Rounds, r => Assert.Equal(3, r.Cards.Count));
        Guid[] writers = h.Results().Rounds.Select(r => r.Cards.Single(c => c.WasAi).PlayerId).ToArray();
        Assert.Equal(2, writers.Distinct().Count());
        Assert.All(writers.Zip(writers.Skip(1)), w => Assert.NotEqual(w.First, w.Second));
        // Both are shown as bots at the end, and the count never told that one of them sat a round out.
        Assert.Equal(2, h.Results().Roles.Count(r => r.WasBot));
        lock (h.Messages)
            Assert.All(h.Messages.Where(m => m.Kind == "progress"), m => Assert.Contains("\"total\":4", m.Json));
    }

    [Fact]
    public async Task A_round_only_one_of_the_humans_wrote_in_is_skipped_and_the_next_one_says_so()
    {
        Harness h = new(humans: 3);
        await h.StartAsync();
        Assert.False(((TownWritingData)h.Room.State.Data!).Skipped);
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "just me"));
        await h.ToAsync(TuringTownStages.Writing, 2);
        Assert.True(((TownWritingData)h.Room.State.Data!).Skipped);
        Assert.DoesNotContain("Lineup 1", Stages(h));

        await h.WriteAsync();
        await h.ToAsync(TuringTownStages.Writing, 3);
        Assert.False(((TownWritingData)h.Room.State.Data!).Skipped);
    }

    [Fact]
    public async Task The_last_player_left_can_play_on()
    {
        Harness h = new(humans: 2);
        await h.StartAsync();
        Assert.True(h.Room.SetDisconnected(h.Humans[1].Id, "conn-1"));
        await h.Engine.NotifyPresenceChangedAsync();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "just me"));
        await h.ToAsync(TuringTownStages.Lineup, 1);
    }

    [Fact]
    public async Task At_the_reveal_each_phone_is_told_its_own_points_and_place()
    {
        Harness h = new(humans: 3);
        await h.ToLineupAsync();
        Assert.Null(h.Engine.YourTurn(h.Humans[0].Id, h.Room.StageSeq)!.Total);
        // The first spots the AI; the other two are fooled.
        await h.FrameAsync(h.Humans[0]);
        await h.ToAsync(TuringTownStages.Reveal, 1);

        YourTurn[] yours = h.Humans.Select(p => h.Engine.YourTurn(p.Id, h.Room.StageSeq)!).ToArray();
        Assert.Equal([(250, 250, 1), (0, 0, 2), (0, 0, 2)], yours.Select(y => (y.Points!.Value, y.Total!.Value, y.Place!.Value)));
        Assert.All(yours, y => Assert.InRange(y.TookMs!.Value, 0, h.Options.FullPointsMs));
        // Bots have no points, so a total on anything public would point at them.
        lock (h.Messages) Assert.DoesNotContain(h.Messages, m => m.Kind == "state" && m.Json.Contains("\"place\""));
    }

    [Fact]
    public async Task Nobody_picking_gives_the_ai_the_game_and_the_whole_award()
    {
        Harness h = new(humans: 3);
        await h.FinishAsync(() => Task.CompletedTask);

        Assert.Equal("Bots", h.Results().Winner);
        Assert.DoesNotContain(h.Engine.Points.Seats, s => s.Value != 0);
        // Everyone missed the one AI among four cards: 0.6 (middling speed) x 1/2 of the value, over all four rounds.
        Assert.Equal(1750 * 3 / 10, h.Engine.Points.Ai);
    }

    [Fact]
    public async Task A_player_who_wrote_nothing_has_no_card_and_can_still_pick()
    {
        Harness h = new(humans: 3);
        await h.StartAsync();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "just me"));
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "and me too"));
        await h.ToAsync(TuringTownStages.Lineup, 1);

        Assert.Equal(3, h.Lineup.Cards.Count);
        Assert.Null(h.CardOf(h.Humans[2]));
        await h.SpotAsync();
        Assert.Equal((3, 3), ((await h.RevealAsync(1)).Spotted, 3));
    }

    [Fact]
    public async Task A_round_nobody_wrote_in_is_skipped()
    {
        Harness h = new(humans: 2);
        await h.StartAsync();
        await h.ToAsync(TuringTownStages.Writing, 2);
        await h.WriteAsync();
        await h.ToAsync(TuringTownStages.Lineup, 2);

        Assert.DoesNotContain("Lineup 1", Stages(h));
        Assert.DoesNotContain("Reveal 1", Stages(h));
    }

    [Fact]
    public async Task A_skipped_last_round_gives_the_ai_the_game()
    {
        Harness h = new(humans: 2);
        await h.ToLineupAsync(h.Options.Rounds - 1, h.SpotAsync);
        await h.SpotAsync();
        await h.ToAsync(TuringTownStages.Writing, h.Options.Rounds);
        await h.ToAsync(TuringTownStages.Results);
        await h.SettleAsync();

        Assert.Equal("Bots", h.Results().Winner);
        Assert.Equal(h.Options.Rounds - 1, h.Results().Rounds.Count);
    }

    [Fact]
    public async Task The_results_show_who_wrote_what()
    {
        Harness h = new(humans: 2, o => o.Rounds = 1);
        await h.StartAsync();
        await h.WriteAsync(i => $"written by number {i}");
        await h.ToAsync(TuringTownStages.Lineup);
        await h.FinishAsync(h.SpotAsync);

        AuthoredRound round = Assert.Single(h.Results().Rounds);
        Assert.Equal(3, round.Cards.Count);
        for (int i = 0; i < 2; i++)
        {
            AuthoredCard card = round.Cards.Single(c => c.PlayerId == h.Humans[i].Id);
            Assert.Equal(($"written by number {i}", h.Humans[i].Alias, false, 0), (card.Text, card.Alias, card.WasAi, card.Picks));
        }
        AuthoredCard ai = round.Cards.Single(c => c.WasAi);
        Assert.Contains(ai.PlayerId, h.BotIds);
        Assert.Equal(2, ai.Picks);
    }

    /// <summary>While <see cref="Hold"/> is set, holds the check of any text but <paramref name="passes"/> until released.</summary>
    private sealed class HoldingFilter(string passes) : IContentFilter
    {
        public volatile bool Hold;
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct)
        {
            if (Hold && text != passes)
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(ct);
            }
            return true;
        }
    }

    /// <summary>
    /// Between two stages the room still shows the one that is over. A count taken then ("everyone has answered") must not
    /// end the next stage as it starts. A pause holds that moment open here.
    /// </summary>
    [Fact]
    public async Task A_late_count_of_the_writing_does_not_end_the_lineup()
    {
        HoldingFilter filter = new("purple zebra socks");
        Harness h = new(humans: 2, o => { o.WritingSeconds = o.QuietLineupSeconds = 600; o.ChatFromRound = 2; }, contentFilter: filter);
        h.Agent.Answer = _ => "purple zebra socks";
        await h.StartAsync();
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[0].Id, "my old bike"));
        await h.UntilAsync(() => h.Agent.AnswerRequests.Count > 0, "the bot's card");
        await h.SettleAsync();

        // The bot's card is now a copy, so it needs a new one after the writing: that is where the filter holds the game.
        filter.Hold = true;
        Assert.Null(await h.Engine.SubmitAnswerAsync(h.Humans[1].Id, "purple zebra socks"));
        await h.UntilAsync(() => filter.Reached.Task.IsCompleted || h.Stage == TuringTownStages.Lineup, "the gap between the stages");
        Assert.True(filter.Reached.Task.IsCompleted, "the bot's card was not replaced after the writing");
        Assert.Null(await h.Engine.SetPausedAsync(true));
        filter.Hold = false;
        filter.Release.SetResult();
        await h.SettleAsync();
        await h.Engine.NotifyPresenceChangedAsync();
        Assert.Null(await h.Engine.SetPausedAsync(false));

        await h.ToAsync(TuringTownStages.Lineup, 1);
        DateTimeOffset opened = h.Time.GetUtcNow();
        await h.UntilAsync(() => (h.Time.GetUtcNow() - opened).TotalSeconds > 60, "a minute into the Lineup");
        Assert.Equal(TuringTownStages.Lineup, h.Stage);
    }

    // ---------------------------------------------------------------- the prompts

    private sealed class Host(IReadOnlyList<string> prompts, string? last = null) : IShowHost
    {
        public List<TopicRequest> Topics { get; } = [];
        public ShowRequest? Asked { get; private set; }

        public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct)
        {
            Asked = request;
            return Task.FromResult(prompts);
        }

        public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct)
        {
            lock (Topics) Topics.Add(request);
            return Task.FromResult(last);
        }
    }

    private static string[] PromptsOf(Harness h)
    {
        lock (h.States) return h.States.Select(s => s.Data).OfType<TownWritingData>().Select(d => d.Prompt).ToArray();
    }

    [Fact]
    public async Task The_hosts_prompts_are_used_and_the_last_one_follows_from_the_room()
    {
        Host host = new(["One thing you hoard?", "Two foods that clash?", "Three words for monday?", "Four?"], "Who would eat burnt toast?");
        Harness h = new(humans: 2, host: host);
        await h.FinishAsync(h.SpotAsync);

        Assert.Equal(["One thing you hoard?", "Two foods that clash?", "Three words for monday?", "Who would eat burnt toast?"], PromptsOf(h));
        // It is asked for once, with what the room wrote and no names.
        TopicRequest topic = Assert.Single(host.Topics);
        Assert.NotEmpty(topic.Answers);
        Assert.DoesNotContain(topic.Answers, a => h.Room.GetSeats().Any(s => a.Contains(s.Alias)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_rooms_family_friendly_setting_reaches_the_host(bool familyFriendly)
    {
        Host host = new([]);
        Harness h = new(humans: 2, host: host, familyFriendly: familyFriendly);
        await h.StartAsync();
        Assert.Equal((familyFriendly, h.Options.Rounds), (host.Asked!.Policy.FamilyFriendly, host.Asked.Count));
    }

    [Fact]
    public async Task Unusable_prompts_from_the_host_are_replaced_and_the_game_goes_on()
    {
        Host host = new(["What is your name?", "", new string('x', TownPrompts.MaxLength + 1), "A fine one?"], "Where do you live?");
        Harness h = new(humans: 2, host: host);
        await h.FinishAsync(h.SpotAsync);

        string[] prompts = PromptsOf(h);
        Assert.Equal("A fine one?", prompts[0]);
        Assert.Equal(4, prompts.Length);
        Assert.All(prompts.Skip(1), p => Assert.Contains(p, TownPrompts.Shuffled(AiKit.Family)));
    }

    private sealed class SlowHost : IShowHost
    {
        public async Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return []; }
        public async Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return null; }
    }

    [Fact]
    public async Task A_host_that_never_answers_holds_nobody_up()
    {
        Harness h = new(humans: 2, host: new SlowHost());
        DateTimeOffset before = h.Time.GetUtcNow();
        await h.StartAsync();
        Assert.True((h.Time.GetUtcNow() - before).TotalSeconds < 10);
        await h.FinishAsync(h.SpotAsync);
    }

    private sealed class RefuseAll : IContentFilter
    {
        public Task<bool> IsAllowedAsync(string text, ContentPolicy policy, CancellationToken ct) => Task.FromResult(false);
    }

    [Fact]
    public async Task With_no_prompt_that_may_be_shown_the_room_goes_back_with_an_error()
    {
        Harness h = new(humans: 2, contentFilter: new RefuseAll());
        Assert.Null(h.Engine.TutorialDone());
        await h.ToAsync(NightStages.Lobby);
        lock (h.Messages) Assert.Contains(h.Messages, m => m.Kind == "error" && m.Json.Contains("Could not prepare game content"));
    }

    // ---------------------------------------------------------------- around the game

    [Fact]
    public async Task After_the_results_the_room_returns_to_the_lobby_without_the_bots()
    {
        Harness h = new(humans: 2);
        await h.FinishAsync(h.SpotAsync);
        Assert.Null(h.Engine.EndResults());
        await h.ToAsync(NightStages.Lobby);

        Assert.Equal(2, h.Room.GetSeats().Count);
        Assert.DoesNotContain(h.Room.GetSeats(), s => s.IsBot);
    }

    /// <summary>Two bots whatever the room, so that any round can have one or two AI's cards.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void There_are_always_two_bots(int humans) => Assert.Equal(2, TuringTownEngine.BotCountFor(humans));

    [Fact]
    public async Task The_finale_gets_the_card_that_fooled_the_most_people_and_the_awards()
    {
        Harness h = new(humans: 3);
        Player framed = h.Humans[0];
        await h.FinishAsync(() => h.FrameAsync(framed));
        // The bots leave the room with the game.
        Guid[] bots = h.BotIds.ToArray();
        Assert.Null(h.Engine.EndResults());
        await h.UntilAsync(() => h.Completion.IsCompleted, "the end of the game");

        GameResult result = h.Result!;
        Assert.True(result.Completed);
        Highlight highlight = Assert.Single(result.Highlights!);
        Assert.Equal(("Framed", framed.Id), (highlight.Title, highlight.PlayerId));
        Assert.Equal(framed.Id, result.Accolades!.Where(a => a.Title == "Most suspected").MaxBy(a => a.Score)!.PlayerId);
        Assert.All(result.Accolades!.Where(a => a.Title == "Master of disguise"), a => Assert.Contains(a.PlayerId, bots));
        // The winning side's bonus and the AI's rounds are side awards, never on a seat.
        Assert.Contains(result.Awards, a => a.Reason == "won Turing Town" && a.Recipient is AwardRecipient.Team);
        Assert.Contains(result.Awards, a => a.Reason == "blending in" && a.Recipient is AwardRecipient.Team);
        Assert.DoesNotContain(result.SeatPoints().Keys, bots.Contains);
    }

    [Fact]
    public async Task A_game_nobody_plays_still_ends_and_has_nothing_to_show()
    {
        Harness h = new(humans: 2);
        await h.UntilAsync(() => h.Completion.IsCompleted, "the end of the game");
        Assert.True(h.Result!.Completed);
        Assert.Empty(h.Result.Highlights ?? []);
        Assert.Empty(h.Result.Accolades ?? []);
    }
}
