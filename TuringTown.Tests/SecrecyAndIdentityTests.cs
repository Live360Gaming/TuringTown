using System.Text.Json;
using System.Text.Json.Serialization;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Tests.Baselines;

namespace TuringTown.Tests;

public class SecrecyAndIdentityTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    // ---------------------------------------------------------------- the secret: who is a bot

    [Fact]
    public async Task Nothing_sent_to_clients_reveals_a_bot_before_the_reveal()
    {
        Harness h = new(humans: 3, o => o.BotMessagesPerRound = 2);
        h.Agent.Chat = _ => "a perfectly human line";
        await h.ToLineupAsync();
        await h.UntilAsync(() => h.Engine.GetTranscript().Count > 0, "bot chat");
        await h.SpotAsync();
        await h.ToAsync(TuringTownStages.Reveal, 1);

        // Everything broadcast up to and including the hook, the writing and the picking (a snapshot under the
        // harness's lock: the engine may still be broadcasting).
        Harness.Sent[] all;
        lock (h.Messages) all = h.Messages.ToArray();
        var beforeReveal = all.Where(m => m.StageAtSend is NightStages.Lobby or NightStages.Planning or TuringTownStages.Tutorial or TuringTownStages.Writing or TuringTownStages.Lineup).ToList();
        Assert.NotEmpty(beforeReveal);
        foreach (var message in beforeReveal)
        {
            // Whole words and keys ("bot", "bots", "isBot", "wasBot", "role"), so an answer such as "Both in one trip"
            // does not count.
            Assert.DoesNotMatch(@"(?i)\b(?:is|was)?bots?\b", message.Json);
            Assert.DoesNotMatch(@"(?i)\broles?\b", message.Json);
        }
    }

    [Fact]
    public async Task The_join_result_has_no_roles_and_no_tokens_and_a_late_joiner_sees_the_chat()
    {
        Harness h = new(humans: 2, o => o.BotMessagesPerRound = 1);
        h.Agent.Chat = _ => "hello from the table";
        await h.ToLineupAsync();
        await h.UntilAsync(() => h.Engine.GetTranscript().Count > 0, "bot chat");

        JoinResult result = new(h.Room.State, h.Room.GetRoster(), h.Room.GetRoster()[0], h.Engine.GetTranscript(), h.Time.GetUtcNow().ToUnixTimeMilliseconds(), h.Engine.GetUnmasked(), h.Room.GetSnapshot());
        string json = JsonSerializer.Serialize(result, Json);

        // A whole word, as in the broadcast checks above: the room's "saboteur" setting contains the letters "bot".
        Assert.DoesNotMatch(@"(?i)\b(?:is|was)?bots?\b", json);
        foreach (Player human in h.Humans)
            Assert.DoesNotContain(human.Token, json);
        Assert.Contains("hello from the table", json);
    }

    [Fact]
    public async Task The_roster_is_sorted_by_alias_so_seat_order_never_gives_a_bot_away()
    {
        Harness h = new(humans: 4);
        await h.SettleAsync();

        string[] aliases = h.Room.GetRoster().Select(p => p.Alias).ToArray();
        Assert.Equal(aliases.OrderBy(a => a, StringComparer.Ordinal), aliases);
    }

    [Fact]
    public async Task Every_role_is_revealed_with_the_results()
    {
        Harness h = new(humans: 2);
        await h.FinishAsync(h.SpotAsync);

        ResultsData results = h.Results();
        Assert.Equal(3, results.Roles.Count);
        Assert.Equal(1, results.Roles.Count(r => r.WasBot));
        Assert.Equal(h.BotId, results.Roles.Single(r => r.WasBot).PlayerId);
    }

    // ---------------------------------------------------------------- the secret: real names

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_real_name_is_sent_with_the_finale_and_never_before_it(bool finale)
    {
        // The second player gave no name, which must not show before the Finale either.
        string?[] names = ["Zebediah", null, "Quillonne"];
        string[] games = finale ? ["turing-town", "witty-bits", "shout-out", "close-call"] : ["witty-bits"];
        await using NightRun run = new(games, finalReveal: finale, names: i => names[i]);
        await run.PlayAsync();

        string[] sent;
        lock (run.Broadcasts.Messages) sent = run.Broadcasts.Messages.ToArray();
        Assert.NotEmpty(sent);
        string[] withName = sent.Where(m => names.Any(n => n is not null && m.Contains(n, StringComparison.OrdinalIgnoreCase))).ToArray();
        // Nor the field itself, so a client cannot tell that somebody left it empty.
        Assert.Equal(withName, sent.Where(m => m.Contains("\"names\"", StringComparison.OrdinalIgnoreCase) || m.Contains("realName", StringComparison.OrdinalIgnoreCase)));

        if (!finale)
        {
            // One game with no Finale: the names stay hidden for good.
            Assert.Empty(withName);
            return;
        }
        FinaleData data = Assert.IsType<FinaleData>(Assert.Single(run.States, s => s.Stage == NightStages.Finale).Data);
        Assert.Single(withName);
        Assert.Equal(new[] { new RealName(run.Players[0].Id, "Zebediah"), new RealName(run.Players[2].Id, "Quillonne") }.OrderBy(n => n.Name), data.Names.OrderBy(n => n.Name));
        Assert.DoesNotContain(data.Names, n => data.Roles.Single(r => r.PlayerId == n.PlayerId).WasBot);

        // The seat keeps its name for the next night, and nothing the lobby shows has it.
        Assert.Equal(2, run.Room.RealNames().Count);
        Assert.DoesNotContain("Zebediah", JsonSerializer.Serialize(new { a = run.Room.Snapshot(), b = run.Room.GetSnapshot(), c = run.Room.GetPlayerInfo(run.Players[0].Id) }, Json));
    }

    [Fact]
    public void No_seat_a_game_reads_holds_a_real_name_and_it_goes_with_the_seat()
    {
        // Games, prompts, logs and the archive get seats, so the name cannot reach them.
        Assert.DoesNotContain(typeof(PlayerSeat).GetProperties(), p => p.Name.Contains("Name", StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(PlayerInfo).GetProperties(), p => p.Name.Contains("Name", StringComparison.Ordinal));

        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? player, out _, "Zebediah"));
        Assert.Equal("Zebediah", Assert.Single(room.RealNames()).Name);
        Assert.True(room.TryRemovePlayer(player!.Id));
        Assert.Empty(room.RealNames());
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("   ", true, null)]
    [InlineData("\u200B\u202E", true, null)]
    [InlineData("  Sam   O'Neil ", true, "Sam O'Neil")]
    [InlineData("Zoë", true, "Zoë")]
    [InlineData("Call me Al", true, "Call me Al")]
    [InlineData("12345678901234567890", false, null)]
    [InlineData("A name that is far too long", false, null)]
    [InlineData("a@example.com", false, null)]
    [InlineData("www.example.com", false, null)]
    public void A_name_is_tidied_and_contact_details_are_refused(string? typed, bool ok, string? name)
    {
        Assert.Equal(ok, PlayerName.TryRead(typed, out string? read));
        if (ok) Assert.Equal(name, read);
    }

    // ---------------------------------------------------------------- identity

    [Fact]
    public void Aliases_are_unique_and_every_face_comes_from_the_human_art()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 8, MinPlayers = 2 });
        for (int i = 0; i < 8; i++)
            Assert.True(room.TryAddPlayer(out _, out _));

        PlayerSeat[] seats = room.GetSeats().ToArray();
        Assert.Equal(8, seats.Select(p => p.Alias).Distinct().Count());
        Assert.All(seats, p => Assert.Contains(p.CharacterId, Characters.All));
    }

    [Fact]
    public void Robots_are_never_handed_out_as_characters()
    {
        Assert.All(Characters.All, key => Assert.StartsWith("character_", key));
        Assert.DoesNotContain(Characters.All, key => key.Contains("robot"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task No_bot_is_unmasked_before_the_results_even_when_every_card_of_its_is_spotted(int humans)
    {
        Harness h = new(humans);
        await h.ToLineupAsync(h.Options.Rounds, h.SpotAsync);
        await h.SpotAsync();
        await h.RevealAsync(h.Options.Rounds);
        Assert.Empty(h.Engine.GetUnmasked());
        Assert.Empty(h.Room.Snapshot().Unmasked);

        await h.ToAsync(TuringTownStages.Results);
        await h.SettleAsync();
        Assert.Equal(h.BotIds.Order(), h.Engine.GetUnmasked().Order());
        Assert.Equal(h.BotIds.Order(), h.Room.Snapshot().Unmasked.Order());
    }

    [Fact]
    public void An_alias_is_a_color_and_a_fruit_with_a_matching_hex_color()
    {
        for (int i = 0; i < 50; i++)
        {
            var (name, color) = Aliases.PickRandom([]);
            Assert.Equal(2, name.Split(' ').Length);
            Assert.Matches("^#[0-9a-f]{6}$", color);
        }
    }

    [Fact]
    public void A_collision_falls_back_to_a_numeric_suffix_instead_of_looping_forever()
    {
        // Take every possible alias, then ask for one more.
        HashSet<string> all = [];
        for (int i = 0; i < 20000 && all.Count < 160; i++)
            all.Add(Aliases.PickRandom([]).Name);

        var (name, _) = Aliases.PickRandom(all);
        Assert.DoesNotContain(name, all);
        Assert.EndsWith("2", name);
    }

    [Fact]
    public void Joining_checks_the_players_secret_token()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions());
        Assert.True(room.TryAddPlayer(out Player? player, out _));

        Assert.True(room.TryGetPlayer(player!.Id, player.Token, out _));
        Assert.False(room.TryGetPlayer(player.Id, "wrong", out _));
        Assert.False(room.TryGetPlayer(player.Id, null, out _));
        Assert.False(room.TryGetPlayer(Guid.NewGuid(), player.Token, out _));
    }

    [Fact]
    public void A_refresh_does_not_mark_the_player_offline_when_the_old_connection_closes_late()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions());
        Assert.True(room.TryAddPlayer(out Player? player, out _));

        room.SetConnected(player!.Id, "old");
        room.SetConnected(player.Id, "new");

        Assert.False(room.SetDisconnected(player.Id, "old"));
        Assert.True(room.GetRoster().Single().Connected);
        Assert.True(room.SetDisconnected(player.Id, "new"));
        Assert.False(room.GetRoster().Single().Connected);
    }

    [Fact]
    public void Nobody_can_join_once_the_game_has_started_and_the_player_limit_holds()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 2, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? first, out _));
        Assert.True(room.TryAddPlayer(out Player? second, out _));
        Assert.False(room.TryAddPlayer(out _, out RoomJoinError full));
        Assert.Equal(RoomJoinError.RoomFull, full);

        Assert.Equal(ReadyError.None, room.TrySetReady(first!.Id, true));
        Assert.Equal(ReadyError.None, room.TrySetReady(second!.Id, true));
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        Assert.False(room.TryAddPlayer(out _, out RoomJoinError started));
        Assert.Equal(RoomJoinError.GameStarted, started);
        Assert.Equal(RoomStartError.NotInLobby, room.TryStart(_ => 1));
    }

    [Fact]
    public void The_game_needs_the_minimum_number_of_players_to_start()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out _, out _));
        Assert.Equal(RoomStartError.NotEnoughPlayers, room.TryStart(_ => 1));
        Assert.Equal(NightStages.Lobby, room.State.Stage);
    }

    [Fact]
    public void The_game_waits_until_every_player_is_ready()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));

        Assert.Equal(ReadyError.None, room.TrySetReady(a!.Id, true));
        Assert.Equal(RoomStartError.NotAllReady, room.TryStart(_ => 1));

        // Un-readying is allowed, and ready shows in the roster.
        Assert.Equal(ReadyError.None, room.TrySetReady(b!.Id, true));
        Assert.Equal(ReadyError.None, room.TrySetReady(b.Id, false));
        Assert.Equal(1, room.GetRoster().Count(p => p.Ready));
        Assert.Equal(RoomStartError.NotAllReady, room.TryStart(_ => 1));

        Assert.Equal(ReadyError.UnknownPlayer, room.TrySetReady(Guid.NewGuid(), true));
        Assert.Equal(ReadyError.None, room.TrySetReady(b.Id, true));
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        Assert.Equal(ReadyError.NotInLobby, room.TrySetReady(b.Id, false));
    }

    [Fact]
    public void A_player_who_stays_offline_in_the_lobby_is_cleared_but_a_quick_return_keeps_the_seat()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));
        room.SetConnected(a!.Id, "a1");
        room.SetConnected(b!.Id, "b1");

        // A drops and comes back before the timer fires: the seat stays.
        Assert.True(room.SetDisconnected(a.Id, "a1"));
        int first = room.GetDisconnectCount(a.Id);
        room.SetConnected(a.Id, "a2");
        Assert.False(room.TryRemoveDisconnected(a.Id, first));
        Assert.Equal(2, room.GetRoster().Count);

        // A drops again: the old timer must not clear them, the new one does.
        Assert.True(room.SetDisconnected(a.Id, "a2"));
        Assert.False(room.TryRemoveDisconnected(a.Id, first));
        Assert.True(room.TryRemoveDisconnected(a.Id, room.GetDisconnectCount(a.Id)));
        Assert.Equal(b.Id, Assert.Single(room.GetSeats()).Id);

        // The next player is now the leader.
        Assert.True(room.IsLeader(b.Id));
    }

    [Fact]
    public void Leaving_the_lobby_frees_the_seat_at_once_and_hands_over_the_lead()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 2, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));
        room.SetConnected(a!.Id, "a1");
        Assert.False(room.TryAddPlayer(out _, out _)); // full

        // Still connected, no grace period: the seat is free straight away.
        Assert.True(room.TryRemovePlayer(a.Id));
        Assert.False(room.TryRemovePlayer(a.Id));
        Assert.True(room.IsLeader(b!.Id));
        Assert.True(room.TryAddPlayer(out _, out _));
    }

    [Fact]
    public void Nobody_can_leave_their_seat_once_the_game_has_started()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));
        room.TrySetReady(a!.Id, true);
        room.TrySetReady(b!.Id, true);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));

        Assert.False(room.TryRemovePlayer(a.Id));
        Assert.Contains(room.GetRoster(), p => p.Id == a.Id);
    }

    [Fact]
    public void Nobody_is_cleared_once_the_game_has_started()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));
        room.SetConnected(a!.Id, "a1");
        room.SetConnected(b!.Id, "b1");
        room.TrySetReady(a.Id, true);
        room.TrySetReady(b.Id, true);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));

        Assert.True(room.SetDisconnected(a.Id, "a1"));
        Assert.False(room.TryRemoveDisconnected(a.Id, room.GetDisconnectCount(a.Id)));
        Assert.Contains(room.GetRoster(), p => p.Id == a.Id && !p.Connected);
    }

    [Fact]
    public void The_first_player_to_join_is_the_leader_and_nobody_else_is()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 6, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? a, out _));
        Assert.True(room.TryAddPlayer(out Player? b, out _));

        Assert.True(room.IsLeader(a!.Id));
        Assert.False(room.IsLeader(b!.Id));
        // The lobby roster names the leader's seat by its lobby key, not by the player's id.
        Assert.Equal(room.GetLobbyKey(a.Id), room.GetRoster().Single(p => p.Leader).Id);
    }

    // ---------------------------------------------------------------- the agent never stalls the game

    private sealed class BrokenAgent : IBotAgent
    {
        public Task<string?> WriteAnswerAsync(AnswerRequest r, CancellationToken ct) => throw new InvalidOperationException("down");
        public Task<string?> NextChatMessageAsync(ChatRequest r, CancellationToken ct) => throw new InvalidOperationException("down");
    }

    private sealed class HangingAgent : IBotAgent
    {
        public async Task<string?> WriteAnswerAsync(AnswerRequest r, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return null; }
        public async Task<string?> NextChatMessageAsync(ChatRequest r, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return null; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_broken_or_hanging_agent_cannot_stop_the_game_and_the_ai_still_has_a_card(bool hangs)
    {
        Harness h = new(humans: 2, o => o.BotMessagesPerRound = 2, agent: hangs ? new HangingAgent() : new BrokenAgent());
        await h.FinishAsync(h.SpotAsync);

        Assert.Equal("Humans", h.Results().Winner);
        Assert.All(h.Results().Rounds, r => Assert.Single(r.Cards, c => c.WasAi));
    }
}
