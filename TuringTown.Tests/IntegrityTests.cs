using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Games;
using TuringTown.Tests.Baselines;

namespace TuringTown.Tests;

/// <summary>
/// The game's secret (which seats are bots) and the order in which the room publishes things. Checked per bot: finding
/// one bot must never give away another, and nothing a client receives may differ between a bot and a human before the
/// reveal. See docs/game-flow.md.
/// </summary>
public class IntegrityTests
{
    /// <summary>A broadcaster that only remembers the states, for tests that drive a room by hand.</summary>
    private sealed class Quiet : IRoomBroadcaster
    {
        public List<GameState> States { get; } = [];
        public Task StateChanged(Room room, GameState state)
        {
            lock (States) States.Add(state);
            return Task.CompletedTask;
        }
        public Task RosterChanged(Room room) => Task.CompletedTask;
        public Task RoomChanged(Room room) => Task.CompletedTask;
        public Task ChatMessage(Room room, ChatMessage message) => Task.CompletedTask;
        public Task Typing(Room room, Guid playerId, bool typing) => Task.CompletedTask;
        public Task Progress(Room room, ProgressInfo progress) => Task.CompletedTask;
        public Task GameError(Room room, string message) => Task.CompletedTask;
        public Task Secret(Room room, Guid playerId, SecretInfo secret) => Task.CompletedTask;
        public Task SeatTaken(Room room, string connectionId) => Task.CompletedTask;
    }

    private static Room LobbyWith(int humans, Func<int, int>? random = null)
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 8, MinPlayers = 2 }, random: random);
        for (int i = 0; i < humans; i++)
        {
            Assert.True(room.TryAddPlayer(out Player? p, out _));
            room.SetConnected(p!.Id, $"conn-{i}");
            Assert.Equal(ReadyError.None, room.TrySetReady(p.Id, true));
        }
        return room;
    }

    // ---------------------------------------------------------------- the lobby gives nobody away

    [Fact]
    public void The_lobby_roster_is_anonymous_and_cannot_be_matched_to_the_players_in_the_game()
    {
        Room room = LobbyWith(3);
        Guid[] ids = room.GetSeats().Select(s => s.Id).ToArray();

        IReadOnlyList<PlayerInfo> lobby = room.GetRoster();
        Assert.Equal(3, lobby.Count);
        Assert.All(lobby, seat =>
        {
            Assert.Equal("", seat.Alias);
            Assert.Equal("", seat.Color);
            Assert.Equal("", seat.CharacterId);
            Assert.DoesNotContain(seat.Id, ids);
            Assert.True(seat.Ready);
        });
        // Ordered by the random key, never by name or by when someone joined.
        Assert.Equal(lobby.Select(s => s.Id).Order(), lobby.Select(s => s.Id));
        // Each player can find their own seat, and only from their own key.
        Assert.All(ids, id => Assert.Contains(lobby, seat => seat.Id == room.GetLobbyKey(id)));
        Assert.Equal(room.GetSeats()[0].Alias, room.GetPlayerInfo(ids[0])!.Value.Alias);

        Assert.Equal(RoomStartError.None, room.TryStart(_ => 2));
        IReadOnlyList<PlayerInfo> game = room.GetRoster();
        Assert.Equal(5, game.Count);
        Assert.All(game, p => Assert.NotEqual("", p.Alias));
        Assert.DoesNotContain(game, p => lobby.Any(seat => seat.Id == p.Id));
    }

    [Fact]
    public void Bots_are_seated_ready_so_every_seat_in_a_game_looks_the_same()
    {
        Room room = LobbyWith(3);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 2));

        Assert.All(room.GetRoster(), p => Assert.True(p.Ready));
        Assert.All(room.GetRoster(), p => Assert.True(p.Connected));
        Assert.DoesNotContain(room.GetSeats(), s => s.IsBot && s.Leader);
    }

    [Fact]
    public void The_game_roster_marks_no_leader_since_the_leader_is_always_human()
    {
        Room room = LobbyWith(2);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));

        Assert.All(room.GetRoster(), p => Assert.False(p.Leader));
        // The leader still learns it from their own view.
        Guid leader = room.GetSeats().First(s => s.Leader).Id;
        Assert.True(room.GetPlayerInfo(leader)!.Value.Leader);
    }

    [Fact]
    public void Faces_are_picked_from_every_human_sprite_whoever_has_one()
    {
        // The pool is every human sprite, in order, with nothing taken out for faces already in use.
        for (int i = 0; i < Characters.All.Length; i++)
            Assert.Equal(Characters.All[i], Characters.PickRandom(_ => i));

        // A random source that always says 0: every human gets the first face, and so do the bots that join later.
        Room room = LobbyWith(3, random: _ => 0);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 2));
        Assert.All(room.GetSeats(), s => Assert.Equal(Characters.All[0], s.CharacterId));

        // A human may pick a face somebody else has.
        Room lobby = LobbyWith(2, random: _ => 3);
        Guid first = lobby.GetSeats()[0].Id;
        Assert.Equal(CharacterChangeError.None, lobby.TryChangeCharacter(first, Characters.All[3]));
        Assert.Equal(CharacterChangeError.None, lobby.TryChangeCharacter(first, Characters.All[5]));
        Assert.Equal(Characters.All[5], lobby.GetPlayerInfo(first)!.Value.CharacterId);
    }

    // ---------------------------------------------------------------- the publication boundary

    [Fact]
    public void Every_publication_raises_Seq_and_only_a_new_stage_raises_StageSeq()
    {
        Room room = LobbyWith(2);
        GameState lobby = room.State;
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        GameState planning = room.State;
        Assert.True(planning.Seq > lobby.Seq);
        Assert.True(planning.StageSeq > lobby.StageSeq);

        GameState tutorial = room.SetState(new GameState(TuringTownModule.Id, TuringTownStages.Tutorial, 0, 0, null, null));
        Assert.True(room.TryUpdateState(TuringTownStages.Tutorial, s => s with { Step = 2 }, out GameState step));
        Assert.Equal(tutorial.Seq + 1, step.Seq);
        Assert.Equal(tutorial.StageSeq, step.StageSeq);

        // Progress for a stage that is over is dropped; the current one is kept for joining clients.
        Assert.False(room.RecordProgress(new ProgressInfo(planning.StageSeq, 1, 2)));
        Assert.True(room.RecordProgress(new ProgressInfo(step.StageSeq, 1, 3)));
        Assert.Equal(new ProgressInfo(step.StageSeq, 1, 3), room.Snapshot().Progress);
        room.SetState(new GameState(TuringTownModule.Id, TuringTownStages.Onboarding, 0, 0, null, null));
        Assert.Null(room.Snapshot().Progress);
    }

    [Fact]
    public async Task A_bot_is_published_with_the_state_that_reveals_it_even_while_that_state_waits_on_a_pause()
    {
        Room room = LobbyWith(2);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        Guid bot = room.GetSeats().Single(s => s.IsBot).Id;
        room.SetState(new GameState(TuringTownModule.Id, TuringTownStages.Transition, 3, 0, null, null));

        GameClock clock = new(new FakeTimeProvider(), CancellationToken.None);
        GameStages stages = new(room, new Quiet(), clock, TuringTownModule.Id, CancellationToken.None);
        Assert.True(clock.Pause());
        long before = room.State.Seq;

        // The engine wants to enter the Reveal, but the host has paused: nothing about the bot may be public yet,
        // because a phone that (re)joins now would draw it as a robot before the reveal.
        Task entering = stages.EnterAsync(TuringTownStages.Reveal, 3, 0, TimeSpan.FromSeconds(5), null, [bot]);
        await Task.Delay(50);
        Assert.False(entering.IsCompleted);
        RoomPublication during = room.Snapshot();
        Assert.Empty(during.Unmasked);
        Assert.Equal(TuringTownStages.Transition, during.State.Stage);
        Assert.Equal(before, during.State.Seq);

        // Resumed: the state and the unmasking become public in the same step.
        Assert.True(clock.Resume());
        await entering.WaitAsync(TimeSpan.FromSeconds(5));
        RoomPublication after = room.Snapshot();
        Assert.Equal(TuringTownStages.Reveal, after.State.Stage);
        Assert.Equal([bot], after.Unmasked);
        Assert.True(after.State.Seq > before);

        // Back in the lobby nothing stays unmasked.
        room.ResetToLobby();
        Assert.Empty(room.Snapshot().Unmasked);
    }

    // ---------------------------------------------------------------- a whole game, checked per bot

    [Fact]
    public async Task Finding_one_bot_never_gives_away_the_other_and_no_payload_tells_a_bot_from_a_human()
    {
        // Five humans get two bots. The whole show is on: five questions, the hot topic, the hot seat, the transitions.
        Harness h = new(humans: 5, o =>
        {
            o.RapidFireSeconds = 5;
            o.HotTopicSeconds = 5;
            o.HotSeatSeconds = 5;
            o.TransitionMaxSeconds = 2;
        });
        Guid[] bots = h.BotIds.ToArray();
        Assert.Equal(2, bots.Length);
        Guid found = bots[0], hidden = bots[1];

        await h.ThroughOnboardingAsync();
        await h.UntilAsync(() => h.Stage == TuringTownStages.Voting && h.Room.State.Data is RoundData { Kind: RoundKind.Final }, "the deciding vote");

        // Before the reveal a joining client gets nobody unmasked.
        Assert.Empty(h.Room.Snapshot().Unmasked);
        int finalVote;
        lock (h.Messages) finalVote = h.Messages.Count;
        foreach (Player human in h.Humans) await h.VoteAsync(human, found);

        // At the reveal: exactly the bot that was voted out, never the other one.
        await h.ToAsync(TuringTownStages.Reveal);
        RoomPublication atReveal = h.Room.Snapshot();
        Assert.Equal(TuringTownStages.Reveal, atReveal.State.Stage);
        Assert.Equal(found, h.LastReveal().Eliminated!.Value.Id);
        Assert.Equal([found], atReveal.Unmasked);

        // At the results every bot is public.
        await h.ToAsync(TuringTownStages.Results);
        Assert.Equal(bots.Order(), h.Room.Snapshot().Unmasked.Order());

        Harness.Sent[] all;
        lock (h.Messages) all = h.Messages.ToArray();
        // Up to the deciding vote's Reveal (the first vote has a Reveal of its own, with nobody voted out).
        int revealAt = all.Select((m, i) => (m, i)).First(x => x.i >= finalVote && x.m.StageAtSend == TuringTownStages.Reveal).i;
        Harness.Sent[] beforeReveal = all.Take(revealAt).ToArray();
        Harness.Sent[] beforeResults = all.TakeWhile(m => m.StageAtSend != TuringTownStages.Results).ToArray();

        // Every part of the show was checked, not just the discussion and the votes.
        foreach (string stage in new[] { TuringTownStages.Onboarding, TuringTownStages.RapidFire, TuringTownStages.HotTopic, TuringTownStages.Transition, TuringTownStages.Discussion, TuringTownStages.Voting })
            Assert.True(beforeReveal.Any(m => m.StageAtSend == stage), $"nothing sent during {stage}: {string.Join(",", beforeReveal.Select(m => m.StageAtSend).Distinct())}");

        // (The first vote's Reveal names the "wasBot" field, empty; it is checked per bot below.)
        foreach (Harness.Sent message in beforeReveal.Where(m => m.StageAtSend != TuringTownStages.Reveal))
        {
            Assert.DoesNotMatch(@"(?i)\b(?:is|was)?bots?\b", message.Json);
            Assert.DoesNotMatch(@"(?i)\broles?\b", message.Json);
        }

        // Every player object in every payload (rosters, and those inside stage data such as the hot seat): no value a
        // bot has that no human has. Who is voted out is public (alive), so only the reveal itself says more.
        List<(Guid Id, JsonElement Info)> infos = beforeReveal.SelectMany(m => PlayerInfos(JsonDocument.Parse(m.Json).RootElement)).ToList();
        Assert.NotEmpty(infos);
        foreach (string field in new[] { "ready", "connected" })
        {
            HashSet<string> human = infos.Where(i => !bots.Contains(i.Id)).Select(i => i.Info.GetProperty(field).GetRawText()).ToHashSet();
            Assert.All(infos.Where(i => bots.Contains(i.Id)), i => Assert.Contains(i.Info.GetProperty(field).GetRawText(), human));
        }
        Assert.DoesNotContain(infos, i => bots.Contains(i.Id) && i.Info.GetProperty("leader").GetBoolean());

        // Until the results, anything that says "was a bot" is about the bot that was found, never the hidden one.
        foreach (Harness.Sent message in beforeResults)
            foreach (JsonElement verdict in Objects(JsonDocument.Parse(message.Json).RootElement)
                         .Where(o => o.TryGetProperty("wasBot", out JsonElement w) && w.ValueKind == JsonValueKind.True))
            {
                // A reveal names who was voted out; a role card names its player.
                Guid named = verdict.TryGetProperty("eliminated", out JsonElement out_) ? out_.GetProperty("id").GetGuid() : verdict.GetProperty("playerId").GetGuid();
                Assert.NotEqual(hidden, named);
            }

        // Every Onboarding progress counts every seat, so the total says nothing about who fills in the form.
        int seats = h.Room.GetSeats().Count;
        List<JsonElement> onboarding = all.Where(m => m.Kind == "progress" && m.StageAtSend == TuringTownStages.Onboarding)
            .Select(m => JsonDocument.Parse(m.Json).RootElement).ToList();
        Assert.NotEmpty(onboarding);
        Assert.All(onboarding, p => Assert.Equal(seats, p.GetProperty("total").GetInt32()));
        Assert.All(onboarding, p => Assert.True(p.GetProperty("done").GetInt32() >= bots.Length));

        // States are published in order: Seq only goes up.
        GameState[] states;
        lock (h.States) states = h.States.ToArray();
        Assert.True(states.Zip(states.Skip(1)).All(pair => pair.Second.Seq > pair.First.Seq));
    }

    [Fact]
    public async Task A_game_reaches_its_results_on_deadlines_alone_when_the_TV_never_answers()
    {
        // Nobody calls TutorialDone or TransitionDone and no human does anything: the server's own deadlines move the
        // game, so a TV in the background (or gone) can never stall it.
        Harness h = new(humans: 2, o =>
        {
            o.RapidFireSeconds = 5;
            o.HotTopicSeconds = 5;
            o.HotSeatSeconds = 5;
            o.TransitionMaxSeconds = 2;
        });
        await h.ToAsync(TuringTownStages.Results);
        Assert.Contains(h.States, s => s.Stage == TuringTownStages.Transition);
    }

    // ---------------------------------------------------------------- abandoned requests

    [Fact]
    public async Task A_seat_whose_phone_never_connects_is_freed_but_a_connected_one_stays()
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 4, MinPlayers = 2 });
        Assert.True(room.TryAddPlayer(out Player? abandoned, out _));
        Assert.True(room.TryAddPlayer(out Player? here, out _));
        room.SetConnected(here!.Id, "conn");
        FakeTimeProvider time = new();

        Task<bool> first = RoomCleanup.RemoveSeatAfterGraceAsync(room, abandoned!.Id, 0, TimeSpan.FromSeconds(60), time, new Quiet());
        Task<bool> second = RoomCleanup.RemoveSeatAfterGraceAsync(room, here.Id, 0, TimeSpan.FromSeconds(60), time, new Quiet());
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(first.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(2));

        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(here.Id, Assert.Single(room.GetSeats()).Id);
    }

    [Fact]
    public async Task A_room_no_TV_ever_hosts_is_removed_but_a_hosted_one_stays()
    {
        FakeTimeProvider time = new();
        Room orphan = new(RoomCode.CreateRandomRoomCode(), new GameOptions());
        Room hosted = new(RoomCode.CreateRandomRoomCode(), new GameOptions());
        hosted.ClaimHost("tv");
        List<Room> removed = [];
        bool Remove(Room room)
        {
            removed.Add(room);
            return true;
        }

        Task<bool> a = RoomCleanup.RemoveUnclaimedRoomAsync(orphan, TimeSpan.FromSeconds(120), time, Remove);
        Task<bool> b = RoomCleanup.RemoveUnclaimedRoomAsync(hosted, TimeSpan.FromSeconds(120), time, Remove);
        time.Advance(TimeSpan.FromSeconds(121));

        Assert.True(await a.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await b.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([orphan], removed);
    }

    [Fact]
    public async Task A_seat_that_is_away_when_the_night_ends_gets_the_lobby_grace_then_is_freed_so_the_next_night_can_start()
    {
        // A phone that died mid-game, or a player who quit mid-game and never came back: back in the lobby the seat is
        // never ready, so without this it would block Start until the TV closed the room.
        await using NightRun run = new(["close-call"]);
        Guid away = run.Room.GetSeats()[1].Id;
        Guid back = run.Room.GetSeats()[2].Id;
        Assert.True(run.Room.SetDisconnected(away, run.Room.ConnectionOf(away)!));
        Assert.True(run.Room.SetDisconnected(back, run.Room.ConnectionOf(back)!));
        await run.PlayAsync();

        // One comes back within the grace; the other does not.
        run.Room.SetConnected(back, "conn-2b");
        run.Time.Advance(run.Room.LobbyDisconnectGrace - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Contains(run.Room.GetSeats(), s => s.Id == away);
        run.Time.Advance(TimeSpan.FromSeconds(2));
        for (int i = 0; i < 100 && run.Room.GetSeats().Any(s => s.Id == away); i++) await Task.Delay(20);

        Guid[] seats = run.Room.GetSeats().Select(s => s.Id).ToArray();
        Assert.DoesNotContain(away, seats);
        Assert.Contains(back, seats);
        foreach (Guid seat in seats) Assert.Equal(ReadyError.None, run.Room.TrySetReady(seat, true));
        Assert.Equal(RoomStartError.None, run.Coordinator.StartGame(run.Room));
    }

    // ---------------------------------------------------------------- seat ownership

    [Fact]
    public void A_newer_connection_takes_the_seat_over_and_the_old_one_can_no_longer_drop_it()
    {
        Room room = LobbyWith(1);
        Guid id = room.GetSeats()[0].Id;
        Assert.True(room.IsCurrentConnection(id, "conn-0"));

        Assert.Equal("conn-0", room.SetConnected(id, "tab-2"));
        Assert.False(room.IsCurrentConnection(id, "conn-0"));
        Assert.True(room.IsCurrentConnection(id, "tab-2"));
        // The same connection joining again replaces nothing.
        Assert.Null(room.SetConnected(id, "tab-2"));

        // The old connection closing later does not mark the seat as away.
        Assert.False(room.SetDisconnected(id, "conn-0"));
        Assert.True(room.GetPlayerInfo(id)!.Value.Connected);
    }

    // ---------------------------------------------------------------- helpers

    private static IEnumerable<JsonElement> Objects(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
            foreach (JsonProperty property in element.EnumerateObject())
                foreach (JsonElement inner in Objects(property.Value))
                    yield return inner;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                foreach (JsonElement inner in Objects(item))
                    yield return inner;
        }
    }

    /// <summary>Every <see cref="PlayerInfo"/> in a payload, however deep.</summary>
    private static IEnumerable<(Guid Id, JsonElement Info)> PlayerInfos(JsonElement root) =>
        Objects(root)
            .Where(o => o.TryGetProperty("alias", out _) && o.TryGetProperty("ready", out _) && o.TryGetProperty("connected", out _)
                        && o.TryGetProperty("leader", out _) && o.TryGetProperty("id", out _))
            .Select(o => (o.GetProperty("id").GetGuid(), o));
}
