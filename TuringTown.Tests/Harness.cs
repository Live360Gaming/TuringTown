using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Services.Storage;

namespace TuringTown.Tests;

/// <summary>
/// A bot agent the tests control: what the bots write and say.
/// </summary>
internal sealed class TestAgent : IBotAgent
{
    public Func<ChatRequest, string?> Chat { get; set; } = _ => null;

    /// <summary>Default: a hand-written answer, as a scripted bot gives. Tests can return bad ones to check the engine replaces them.</summary>
    public Func<AnswerRequest, string?> Answer { get; set; } = r => TownPrompts.ScriptedAnswer(r.Prompt, r.RoomAnswers, r.Context.Key.BotId);

    /// <summary>Every request the engine made, so tests can check what a bot was (and was not) told.</summary>
    public List<ChatRequest> ChatRequests { get; } = [];
    public List<AnswerRequest> AnswerRequests { get; } = [];

    public Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct)
    {
        lock (AnswerRequests) AnswerRequests.Add(request);
        return Task.FromResult(Answer(request));
    }

    /// <summary>When set, answers chat instead of <see cref="Chat"/> (so a test can make the agent take time).</summary>
    public Func<ChatRequest, CancellationToken, Task<string?>>? ChatAsync { get; set; }

    public Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct)
    {
        lock (ChatRequests) ChatRequests.Add(request);
        return ChatAsync is { } async ? async(request, ct) : Task.FromResult(Chat(request));
    }
}

internal static class TestContext
{
    /// <summary>A context for a request a test builds by hand.</summary>
    public static BotContext For(string alias) =>
        new(new BotKey(Guid.NewGuid(), Guid.NewGuid()), alias, 1, ["Blue Kiwi", "Green Pear"], [], [], [], StyleProfile.Empty);

    /// <summary>A chat turn in a Lineup of three cards, of which the bot wrote number 2.</summary>
    public static ChatRequest Chat(BotContext context, IReadOnlyList<ChatLine>? recent = null, IReadOnlyList<ChatLine>? mentions = null, ContentPolicy? policy = null) =>
        new(policy ?? new ContentPolicy(true), "What snack could you eat forever?",
            [new LineupCard("1", "cold noodles"), new LineupCard("2", "salty popcorn"), new LineupCard("3", "grapes, frozen ones")], "2",
            recent ?? [], mentions ?? [], context);
}

/// <summary>Rooms for tests.</summary>
internal static class TestRooms
{
    /// <summary>A lobby with <paramref name="humans"/> players, each connected and ready (6 seats unless <paramref name="options"/> says otherwise).</summary>
    public static Room ReadyLobby(int humans, out Player[] players, GameOptions? options = null, IReadOnlyList<LobbyGame>? games = null,
        Func<int, int>? random = null, Func<int, string?>? names = null)
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), options ?? new GameOptions { MaxPlayers = 6, MinPlayers = 2 }, games, random);
        players = new Player[humans];
        for (int i = 0; i < humans; i++)
        {
            Assert.True(room.TryAddPlayer(out Player? p, out RoomJoinError error, names?.Invoke(i)), $"join {i}: {error}");
            room.SetConnected(p!.Id, $"conn-{i}");
            Assert.Equal(ReadyError.None, room.TrySetReady(p.Id, true));
            players[i] = p;
        }
        return room;
    }
}

/// <summary>
/// A broadcaster for tests: keeps every published state, progress count and error, and ignores the rest. A harness
/// derives from it and overrides only what it watches.
/// </summary>
internal class TestBroadcaster : IRoomBroadcaster
{
    public List<GameState> States { get; } = [];
    public List<(int Done, int Total)> ProgressEvents { get; } = [];
    public List<string> Errors { get; } = [];

    public virtual Task StateChanged(Room room, GameState state)
    {
        lock (States) States.Add(state);
        return Task.CompletedTask;
    }

    public virtual Task Progress(Room room, ProgressInfo progress)
    {
        lock (ProgressEvents) ProgressEvents.Add((progress.Done, progress.Total));
        return Task.CompletedTask;
    }

    public virtual Task GameError(Room room, string message)
    {
        lock (Errors) Errors.Add(message);
        return Task.CompletedTask;
    }

    public virtual Task RosterChanged(Room room) => Task.CompletedTask;
    public virtual Task RoomChanged(Room room) => Task.CompletedTask;
    public virtual Task ChatMessage(Room room, ChatMessage message) => Task.CompletedTask;
    public virtual Task Typing(Room room, Guid playerId, bool typing) => Task.CompletedTask;
    public virtual Task SeatTaken(Room room, string connectionId) => Task.CompletedTask;
    public virtual Task Secret(Room room, Guid playerId, SecretInfo secret) => Task.CompletedTask;
    public virtual Task YourTurn(Room room, Guid playerId, YourTurn yours) => Task.CompletedTask;
}

/// <summary>
/// A room with a running engine on a fake clock. It records everything the engine broadcasts as JSON, exactly
/// as SignalR would send it, so tests can check what clients could see.
/// </summary>
internal sealed class Harness : IRoomBroadcaster
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public record Sent(string Kind, string StageAtSend, string Json);

    public Room Room { get; }
    public FakeTimeProvider Time { get; } = new();
    public TestAgent Agent { get; } = new();
    public InMemoryGameArchive Archive { get; } = new();
    public TuringTownEngine Engine { get; }
    public TuringTownOptions Options { get; } = new()
    {
        TutorialMaxSeconds = 10,
        WritingSeconds = 10,
        // The chat is open from the first round, so a test of it need not play one first. GameFlowTests uses the real rule.
        ChatFromRound = 1,
        QuietLineupSeconds = 10,
        LineupSeconds = 10,
        FinalLineupSeconds = 10,
        // One AI's card a round, so a test knows its cards. Tests of the rounds with two turn this up.
        TwoAiRoundPercent = 0,
        RevealSeconds = 2,
        ResultsSeconds = 5,
        BotAnswerMinDelayMs = 0,
        BotAnswerMaxDelayMs = 0,
        BotAnswerLatestMs = 3000,
        BotPickMinDelayMs = 0,
        BotPickMaxDelayMs = 0,
        BotMessagesPerRound = 0,
        BotChatMinDelayMs = 0,
        BotChatMaxDelayMs = 0,
        BotMentionReplyMinDelayMs = 0,
        BotMentionReplyMaxDelayMs = 0,
        // The chat is short here; tests of its last seconds turn these on.
        BotLastLineMs = 0,
        BotEndMarginMs = 0,
        ChatMinIntervalMs = 1000,
        BotTypingMsPerChar = 0,
        // The tests look for the exact words; BotTypingTests turns slips on.
        BotCardTypoPercent = 0,
        BotChatTypoPercent = 0,
        BotMentionIgnorePercent = 0
    };

    public List<Player> Humans { get; } = [];
    public List<GameState> States { get; } = [];
    public List<Sent> Messages { get; } = [];

    public Harness(int humans, Action<TuringTownOptions>? configure = null, GameOptions? gameOptions = null, IBotAgent? agent = null, IGameArchive? archive = null, IContentFilter? contentFilter = null, bool familyFriendly = true, IShowHost? host = null, NightContext? night = null, int? bots = null)
    {
        configure?.Invoke(Options);
        Room = TestRooms.ReadyLobby(humans, out Player[] players, gameOptions);
        Humans.AddRange(players);

        Assert.Equal(RoomSettingsError.None, Room.TryUpdateSettings(null, familyFriendly));
        Assert.Equal(RoomStartError.None, Room.TryStart(n => bots ?? TuringTownEngine.BotCountFor(n)));
        // Outside a game night the engine is the whole game, so the room goes straight to its first stage.
        Room.SetState(new GameState(TuringTownModule.Id, TuringTownStages.Tutorial, 0, 0, null, null));
        Engine = new TuringTownEngine(Room, agent ?? Agent, host ?? new ScriptedShowHost(), archive ?? Archive, contentFilter ?? new AllowAllContentFilter(), this, Time, Options, NullLogger.Instance, night);
        Completion = PlayAloneAsync();
    }

    /// <summary>Completes when the game has ended and the room is back in the lobby.</summary>
    public Task Completion { get; }

    /// <summary>What the game handed to the night (once <see cref="Completion"/> is done).</summary>
    public GameResult? Result { get; private set; }

    // Outside a game night the game is the whole night: play it, then put the room back in the lobby as the night would.
    private async Task PlayAloneAsync()
    {
        await Task.Yield();
        Result = await Task.Run(Engine.PlayAsync);
        Room.ResetToLobby();
        await StateChanged(Room, Room.State);
        await RosterChanged(Room);
    }

    public string Stage => Room.State.Stage;

    /// <summary>The bot that writes in round 1 (they take turns in the order of their ids).</summary>
    public Guid BotId => BotIds.Order().First();

    public IEnumerable<Guid> BotIds => Room.GetSeats().Where(s => s.IsBot).Select(s => s.Id);

    /// <summary>The Lineup on the TV (call while it runs).</summary>
    public LineupData Lineup => (LineupData)Room.State.Data!;

    /// <summary>The number of the card this human wrote, as their own phone is told, or null when they wrote none.</summary>
    public string? CardOf(Player player) => Engine.YourTurn(player.Id, Room.StageSeq)!.Answers![0];

    /// <summary>The cards no human wrote. A test knows them only by asking for every human's own.</summary>
    public string[] AiCards => Lineup.Cards.Select(c => c.Id).Except(Humans.Select(CardOf)).Select(id => id!).ToArray();

    /// <summary>
    /// Moves the fake clock forward until the condition holds. The engine runs on other threads, so this
    /// alternates small time steps with real pauses to let it catch up.
    /// </summary>
    public async Task UntilAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 4000; i++)
        {
            if (condition()) return;
            Time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1);
        }
        throw new TimeoutException($"Never reached: {what} (stuck in {Stage})");
    }

    public Task ToAsync(string stage, int? round = null) =>
        UntilAsync(() => Stage == stage && (round is null || Room.State.Round == round), $"{stage} {round}");

    /// <summary>
    /// Waits (without moving the clock) for the engine's background work to settle.
    /// </summary>
    public async Task SettleAsync() => await Task.Delay(50);

    private static readonly string[] SomeAnswers =
        ["tacos forever", "a very long nap", "my old bike", "rain on the roof", "seven loud cats", "burnt toast", "the good scissors", "karaoke"];

    /// <summary>Ends the hook, which leaves the game writing its first round.</summary>
    public async Task StartAsync()
    {
        Assert.Null(Engine.TutorialDone());
        await ToAsync(TuringTownStages.Writing, 1);
    }

    /// <summary>Every human answers the round's prompt, each something of their own.</summary>
    public async Task WriteAsync(Func<int, string>? text = null)
    {
        for (int i = 0; i < Humans.Count; i++)
            Assert.Null(await Engine.SubmitAnswerAsync(Humans[i].Id, text?.Invoke(i) ?? SomeAnswers[i]));
    }

    /// <summary>
    /// From the hook or a running round to the Lineup of <paramref name="round"/>. Everyone writes in every round on the way;
    /// nobody picks unless <paramref name="picks"/> does.
    /// </summary>
    public async Task ToLineupAsync(int round = 1, Func<Task>? picks = null)
    {
        if (Stage == TuringTownStages.Tutorial) await StartAsync();
        for (int r = Math.Max(1, Room.State.Round); r <= round; r++)
        {
            if (Room.State.Round < r) await ToAsync(TuringTownStages.Writing, r);
            if (Stage == TuringTownStages.Writing) await WriteAsync();
            await ToAsync(TuringTownStages.Lineup, r);
            if (r < round && picks is not null) await picks();
        }
    }

    /// <summary>The player locks in these cards.</summary>
    public async Task PickAsync(Player player, params string?[] cards) => Assert.Null(await Engine.LockInAsync(player.Id, cards));

    /// <summary>Every human picks every AI's card, and nothing else.</summary>
    public async Task SpotAsync()
    {
        string[] cards = AiCards;
        foreach (Player human in Humans) await PickAsync(human, cards);
    }

    /// <summary>Everyone picks <paramref name="framed"/>'s card, and they pick an AI's.</summary>
    public async Task FrameAsync(Player framed)
    {
        string ai = AiCards[0];
        string? theirs = CardOf(framed);
        foreach (Player human in Humans) await PickAsync(human, human.Id == framed.Id ? ai : theirs);
    }

    /// <summary>Plays from here to the end; <paramref name="picks"/> runs in every Lineup. Leaves the game at Results.</summary>
    public async Task FinishAsync(Func<Task> picks)
    {
        await ToLineupAsync(Options.Rounds, picks);
        await picks();
        await ToAsync(TuringTownStages.Results);
        // The room is in a stage a moment before its broadcast is recorded.
        await UntilAsync(() => { lock (States) return States.Any(s => s.Stage == TuringTownStages.Results); }, "the Results broadcast");
    }

    public async Task<LineupRevealData> RevealAsync(int round)
    {
        await ToAsync(TuringTownStages.Reveal, round);
        return (LineupRevealData)Room.State.Data!;
    }

    public ResultsData Results() => (ResultsData)States.Last(s => s.Stage == TuringTownStages.Results).Data!;

    private void Record(string kind, object payload)
    {
        lock (Messages)
            Messages.Add(new Sent(kind, Room.State.Stage, JsonSerializer.Serialize(payload, Json)));
    }

    public Task StateChanged(Room room, GameState state)
    {
        lock (States) States.Add(state);
        Record("state", state);
        return Task.CompletedTask;
    }

    public Task RosterChanged(Room room)
    {
        Record("roster", room.GetRoster());
        return Task.CompletedTask;
    }

    public Task RoomChanged(Room room)
    {
        Record("room", room.GetSnapshot());
        return Task.CompletedTask;
    }

    /// <summary>What was told to one player alone (never a broadcast, so it is not in <see cref="Messages"/>).</summary>
    public List<(Guid PlayerId, SecretInfo Secret)> Secrets { get; } = [];

    public Task Secret(Room room, Guid playerId, SecretInfo secret)
    {
        lock (Secrets) Secrets.Add((playerId, secret));
        return Task.CompletedTask;
    }

    /// <summary>What each phone was told about its own turn, alone (never a broadcast, so it is not in <see cref="Messages"/>).</summary>
    public List<(Guid PlayerId, YourTurn Yours)> YourTurns { get; } = [];

    public Task YourTurn(Room room, Guid playerId, YourTurn yours)
    {
        lock (YourTurns) YourTurns.Add((playerId, yours));
        return Task.CompletedTask;
    }

    public Task ChatMessage(Room room, ChatMessage message)
    {
        Record("chat", message);
        return Task.CompletedTask;
    }

    /// <summary>Typing indicators as (player, typing) in order. Kept apart from <see cref="Messages"/>.</summary>
    public List<(Guid PlayerId, bool Typing)> TypingEvents { get; } = [];

    public Task Typing(Room room, Guid playerId, bool typing)
    {
        lock (TypingEvents) TypingEvents.Add((playerId, typing));
        return Task.CompletedTask;
    }

    public Task Progress(Room room, ProgressInfo progress)
    {
        Record("progress", progress);
        return Task.CompletedTask;
    }

    /// <summary>Connections told that another connection took their seat over.</summary>
    public List<string> SeatTakenEvents { get; } = [];

    public Task SeatTaken(Room room, string connectionId)
    {
        lock (SeatTakenEvents) SeatTakenEvents.Add(connectionId);
        return Task.CompletedTask;
    }

    public Task GameError(Room room, string message)
    {
        Record("error", message);
        return Task.CompletedTask;
    }
}
