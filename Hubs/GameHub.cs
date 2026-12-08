using Microsoft.AspNetCore.SignalR;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Games;

namespace TuringTown.Hubs;

/// <summary>
/// Real-time channel for a room. Hosts and players authenticate with the tokens they were given over HTTP.
/// Each room is a SignalR group named after its room code.
///
/// Server to client: StateChanged(GameState), RosterChanged(PlayerInfo[]), ChatMessage(ChatMessage), Progress({done, total}).
/// Calls every game shares (pause, tutorial, continue) go through the room's <see cref="GameNight"/>; a game's own
/// actions go through <see cref="Act"/> (checked by <see cref="GameActionRouter"/>). The older per-game methods are
/// shims onto the same path for one release.
/// Client to server: the methods below. See docs/game-flow.md.
/// </summary>
public sealed class GameHub(RoomManager roomManager, GameCoordinator games, GameActionRouter router, IRoomBroadcaster broadcaster, TimeProvider time) : Hub
{
    private const string RoleKey = "role";
    private const string RoomKey = "room";
    private const string PlayerKey = "player";

    private Room FindRoom(string roomCode)
    {
        if (!RoomCode.TryFromString(roomCode, out RoomCode code) || !roomManager.TryGetRoom(code, out Room? room) || room is null)
            throw new HubException("Room not found.");
        return room;
    }

    /// <summary>
    /// What a joining client starts from. The state, roster, unmasked bots and progress come from one
    /// <see cref="Room.Snapshot"/>, so they always agree. A player also gets their own seat (<paramref name="playerId"/>):
    /// their full info, their lobby key, a secret role if they have one, and what they already did in this stage.
    /// </summary>
    private JoinResult BuildJoinResult(Room room, Guid? playerId)
    {
        games.TryGetNight(room, out GameNight? night);
        IReadOnlyList<ChatMessage> transcript = night?.GetTranscript() ?? [];
        RoomPublication published = room.Snapshot();
        games.TryGetEngine(room, out IGameEngine? engine);

        PlayerInfo? you = playerId is { } id ? room.GetPlayerInfo(id) : null;
        // Only the player it concerns gets a secret (the Imposter), and only while that game runs.
        SecretInfo? secret = playerId is { } pid && engine is IHasSecrets secrets ? secrets.SecretFor(pid) : null;
        YourTurn? yours = playerId is { } me && engine is IKnowsYourTurn turns ? turns.YourTurn(me, published.State.StageSeq) : null;

        return new JoinResult(published.State, published.Roster, you, transcript, time.GetUtcNow().ToUnixTimeMilliseconds(),
            published.Unmasked, room.GetSnapshot(), secret)
        {
            YouKey = playerId is { } key ? room.GetLobbyKey(key) : null,
            Progress = published.Progress,
            Yours = yours
        };
    }

    public async Task<JoinResult> JoinAsHost(string roomCode, string hostToken)
    {
        Room room = FindRoom(roomCode);
        if (!room.IsHost(hostToken))
            throw new HubException("Invalid host token.");

        Context.Items[RoleKey] = "host";
        Context.Items[RoomKey] = room;
        room.ClaimHost();
        await Groups.AddToGroupAsync(Context.ConnectionId, room.Code.ToString());
        return BuildJoinResult(room, null);
    }

    public async Task<JoinResult> JoinAsPlayer(string roomCode, Guid playerId, string playerToken)
    {
        Room room = FindRoom(roomCode);
        if (!room.TryGetPlayer(playerId, playerToken, out Player? player) || player is null)
            throw new HubException("Invalid player.");

        Context.Items[RoleKey] = "player";
        Context.Items[RoomKey] = room;
        Context.Items[PlayerKey] = player.Id;
        await Groups.AddToGroupAsync(Context.ConnectionId, room.Code.ToString());

        // The newest connection owns the seat. An older one (another tab, or a phone that came back on a new
        // connection before the old one timed out) leaves the room's group, is told so, and can no longer act for it.
        if (room.SetConnected(player.Id, Context.ConnectionId) is { } previous)
        {
            await Groups.RemoveFromGroupAsync(previous, room.Code.ToString());
            await broadcaster.SeatTaken(room, previous);
        }

        await broadcaster.RosterChanged(room);
        await NotifyPresence(room);
        return BuildJoinResult(room, player.Id);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(RoomKey, out object? r) && r is Room room
            && Context.Items.TryGetValue(PlayerKey, out object? p) && p is Guid playerId
            && room.SetDisconnected(playerId, Context.ConnectionId))
        {
            await broadcaster.RosterChanged(room);
            await NotifyPresence(room);

            // In the lobby the seat is only held for a short while (a refresh comes straight back).
            if (room.State.Stage == NightStages.Lobby)
                _ = ClearFromLobbyAfterGraceAsync(room, playerId, room.GetDisconnectCount(playerId));
        }
        else if (Context.Items.TryGetValue(RoleKey, out object? role) && role as string == "host"
                 && Context.Items.TryGetValue(RoomKey, out object? hr) && hr is Room hostRoom
                 && games.TryGetEngine(hostRoom, out IGameEngine? engine) && engine is IHasPause { IsPaused: true } pausable)
        {
            // Only the host can resume, so a game it paused must not stay frozen after the host is gone.
            await pausable.SetPausedAsync(false);
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task ClearFromLobbyAfterGraceAsync(Room room, Guid playerId, int disconnectCount)
    {
        try
        {
            await Task.Delay(room.LobbyDisconnectGrace, time);
            if (!room.TryRemoveDisconnected(playerId, disconnectCount)) return;

            // The TV owns the room, so it stays open; if the leader left, the next player to have joined leads now.
            await broadcaster.RosterChanged(room);
        }
        catch (Exception)
        {
            // Nothing to do: the seat stays and is cleared the next time the player drops.
        }
    }

    // A form or vote must not wait for a player who left.
    private async Task NotifyPresence(Room room)
    {
        if (games.TryGetNight(room, out GameNight? night) && night is not null)
            await night.NotifyPresenceChangedAsync();
    }

    // ---------------------------------------------------------------- host

    /// <summary>Starts the game. The host can, and so can the leader (the first player to join).</summary>
    public Task StartGame()
    {
        Room room = RequireHostOrLeader();

        string? error = games.StartGame(room) switch
        {
            RoomStartError.None => null,
            RoomStartError.NotInLobby => "The game has already started.",
            RoomStartError.NotEnoughPlayers => "Not enough players to start.",
            RoomStartError.NotAllReady => "Waiting for everyone to be ready.",
            _ => "Could not start the game."
        };
        return error is null ? Task.CompletedTask : throw new HubException(error);
    }

    /// <summary>
    /// The host or the leader quits: everyone else is told the room is closed, the game stops and the code stops working.
    /// </summary>
    public Task CloseRoom()
    {
        Room room = RequireHostOrLeader();
        string reason = Context.Items.TryGetValue(RoleKey, out object? role) && role as string == "host" ? "host" : "leader";
        return CloseRoomAsync(room, reason, Context.ConnectionId);
    }

    /// <summary>
    /// A player leaves the lobby on purpose: their seat is freed at once (no grace period) and, if they led, the next
    /// player leads. Once a game has started there is nothing to free, so this just lets them go.
    /// </summary>
    public async Task LeaveRoom()
    {
        (Room room, Guid playerId) = RequirePlayer();
        // Forget the seat first, so the disconnect that follows does not start a lobby grace timer for it.
        Context.Items.Remove(PlayerKey);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, room.Code.ToString());
        if (room.TryRemovePlayer(playerId))
        {
            await broadcaster.RosterChanged(room);
            return;
        }

        // In a game: they are now away, like a dropped phone, so nobody waits for them.
        if (room.SetDisconnected(playerId, Context.ConnectionId))
        {
            await broadcaster.RosterChanged(room);
            await NotifyPresence(room);
        }
    }

    private async Task CloseRoomAsync(Room room, string reason, string? exceptConnectionId)
    {
        string group = room.Code.ToString();
        IClientProxy clients = exceptConnectionId is null ? Clients.Group(group) : Clients.GroupExcept(group, exceptConnectionId);
        await clients.SendAsync("RoomClosed", reason);
        roomManager.Remove(room.Code);
        games.StopGame(room);
    }

    /// <summary>The host pauses (true) or resumes (false) the game: the stage clock stops and nobody can chat or vote.</summary>
    public async Task SetPaused(bool paused) => Throw(await RequireEngine<IHasPause>(RequireHost()).SetPausedAsync(paused));

    /// <summary>Host reports which tutorial step is showing, so phones can follow along.</summary>
    public async Task TutorialStep(int step) => Throw(await RequireEngine<IHasTutorial>(RequireHost()).TutorialStepAsync(step));

    /// <summary>The tutorial is over: the host says it finished (or skipped it), or the leader (the first player) skipped it.</summary>
    public Task TutorialDone()
    {
        Throw(RequireEngine<IHasTutorial>(RequireHostOrLeader()).TutorialDone());
        return Task.CompletedTask;
    }

    /// <summary>
    /// The host, or the leader (the first player), moves the night on: past a game's results, past the scoreboard to
    /// the next game, or from the finale back to the lobby.
    /// </summary>
    /// <remarks>
    /// <paramref name="stageSeq"/> is the <see cref="GameState.StageSeq"/> of the screen the button was pressed on.
    /// There is no form without it: a stale or duplicate press must never move the night past a stage. Clients built
    /// before this cannot be in a running room (rooms live in memory, so a deploy ends them).
    /// </remarks>
    public Task ContinueNight(long stageSeq)
    {
        Throw(RequireNight(RequireHostOrLeader()).Continue(stageSeq));
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- game actions

    /// <summary>
    /// A game's own action (an answer, a vote, a buzz) for the stage entry it names. The actor is this connection: the host,
    /// or the seat it joined. A refusal is returned with its code and message; only a connection that has not joined
    /// throws.
    /// </summary>
    public async Task<ActResult> Act(ActRequest request)
    {
        if (!Context.Items.TryGetValue(RoomKey, out object? r) || r is not Room room) throw new HubException("Join the room first.");

        GameActor actor;
        if (Context.Items.TryGetValue(RoleKey, out object? role) && role as string == "host")
            actor = GameActor.Host;
        else if (Context.Items.TryGetValue(PlayerKey, out object? p) && p is Guid playerId)
        {
            // Only the connection that owns the seat may act for it (see JoinAsPlayer).
            if (!room.IsCurrentConnection(playerId, Context.ConnectionId)) return ActResult.Fail(ActError.SeatTaken, SeatTakenMessage);
            actor = GameActor.Player(playerId);
        }
        else
            throw new HubException("Join the room first.");

        return await router.DispatchAsync(room, actor, request, Context.ConnectionAborted);
    }

    // The methods before Act, kept for one release (see docs/game-flow.md, "Act"). Each checks the caller as it always did,
    // then sends the same action through the router for the running game's current stage entry.

    /// <summary>Turing Town: one answer per question, the written text or the ids of the chosen options.</summary>
    public Task SubmitOnboarding(OnboardingAnswer[] answers) => SeatAction(nameof(SubmitOnboarding), new { answers });

    /// <summary>Turing Town: write (or rewrite) one of your five public answers (<c>q1</c> to <c>q5</c>).</summary>
    public Task SubmitRapidAnswer(string questionId, string text) => SeatAction(nameof(SubmitRapidAnswer), new { questionId, text });

    /// <summary>Turing Town: write (or rewrite) your answer to the hot topic.</summary>
    public Task SubmitHotTopic(string text) => SeatAction(nameof(SubmitHotTopic), new { text });

    /// <summary>Turing Town: the TV finished explaining a part, or the leader skipped it.</summary>
    public async Task TransitionDone(string beat)
    {
        (Room room, GameActor actor) = RequireHostOrLeaderActor();
        Throw(await router.DispatchLegacyAsync(room, actor, nameof(TransitionDone), new { beat }, Context.ConnectionAborted));
    }

    public Task SendChat(string text) => SeatAction(nameof(SendChat), new { text });

    /// <summary>The player started (true) or stopped (false) typing in the chat box. Never refused: a late signal is dropped.</summary>
    public async Task SetTyping(bool typing)
    {
        (Room room, Guid playerId) = RequirePlayer();
        await router.DispatchLegacyAsync(room, GameActor.Player(playerId), nameof(SetTyping), new { typing }, Context.ConnectionAborted);
    }

    public Task CastVote(Guid targetPlayerId) => SeatAction(nameof(CastVote), new { target = targetPlayerId });

    /// <summary>Witty Bits: write (or rewrite) the answer to one of your prompts.</summary>
    public Task SubmitWittyAnswer(string promptId, string text) => SeatAction(nameof(SubmitWittyAnswer), new { promptId, text });

    /// <summary>Shout Out: pick the trivia categories you like (up to the limit). Can be changed until the vote ends.</summary>
    public Task ShoutOutCategories(string[] categoryIds) => SeatAction(nameof(ShoutOutCategories), new { categoryIds });

    /// <summary>Shout Out: buzz in. The first buzz once the answers are up gets to answer.</summary>
    public Task Buzz() => SeatAction(nameof(Buzz), new { });

    /// <summary>Shout Out: the buzzer picks an answer (<c>a</c> to <c>d</c>).</summary>
    public Task ShoutOutAnswer(string optionId) => SeatAction(nameof(ShoutOutAnswer), new { optionId });

    /// <summary>Witty Bits: vote for one answer in the current matchup (by its id, <c>a</c>, <c>b</c>, ...).</summary>
    public Task CastWittyVote(string answerId) => SeatAction(nameof(CastWittyVote), new { answerId });

    private async Task SeatAction(string hubMethod, object payload)
    {
        (Room room, Guid playerId) = RequirePlayer();
        Throw(await router.DispatchLegacyAsync(room, GameActor.Player(playerId), hubMethod, payload, Context.ConnectionAborted));
    }

    // ---------------------------------------------------------------- lobby

    /// <summary>
    /// While waiting in the lobby, switch to any character (faces may repeat). Returns your own updated info: the
    /// lobby roster is anonymous, so it does not carry your face.
    /// </summary>
    public async Task<PlayerInfo?> ChangeCharacter(string characterId)
    {
        (Room room, Guid playerId) = RequirePlayer();
        string? error = room.TryChangeCharacter(playerId, characterId) switch
        {
            CharacterChangeError.None => null,
            CharacterChangeError.NotInLobby => "Characters can only be changed in the lobby.",
            _ => "Unknown character."
        };
        Throw(error);
        await broadcaster.RosterChanged(room);
        return room.GetPlayerInfo(playerId);
    }

    /// <summary>While waiting in the lobby, mark yourself ready (or not).</summary>
    public async Task SetReady(bool ready)
    {
        (Room room, Guid playerId) = RequirePlayer();
        string? error = room.TrySetReady(playerId, ready) switch
        {
            ReadyError.None => null,
            ReadyError.NotInLobby => "You can only get ready in the lobby.",
            _ => "Join the room first."
        };
        Throw(error);
        await broadcaster.RosterChanged(room);
    }

    // ---------------------------------------------------------------- helpers

    private Room RequireHostOrLeader() => RequireHostOrLeaderActor().Room;

    private (Room Room, GameActor Actor) RequireHostOrLeaderActor()
    {
        if (Context.Items.TryGetValue(RoleKey, out object? role) && role as string == "player"
            && Context.Items.TryGetValue(RoomKey, out object? r) && r is Room room
            && Context.Items.TryGetValue(PlayerKey, out object? p) && p is Guid playerId)
        {
            if (!room.IsCurrentConnection(playerId, Context.ConnectionId)) throw new HubException(SeatTakenMessage);
            return room.IsLeader(playerId) ? (room, GameActor.Player(playerId)) : throw new HubException("Only the host or the first player can do that.");
        }
        return (RequireHost(), GameActor.Host);
    }

    private Room RequireHost()
    {
        if (!Context.Items.TryGetValue(RoleKey, out object? role) || role as string != "host"
            || !Context.Items.TryGetValue(RoomKey, out object? r) || r is not Room room)
            throw new HubException("Only the host can do that.");
        return room;
    }

    private (Room, Guid) RequirePlayer()
    {
        if (!Context.Items.TryGetValue(RoleKey, out object? role) || role as string != "player"
            || !Context.Items.TryGetValue(RoomKey, out object? r) || r is not Room room
            || !Context.Items.TryGetValue(PlayerKey, out object? p) || p is not Guid playerId)
            throw new HubException("Join the room first.");
        // Only the connection that owns the seat may act for it (see JoinAsPlayer).
        if (!room.IsCurrentConnection(playerId, Context.ConnectionId))
            throw new HubException(SeatTakenMessage);
        return (room, playerId);
    }

    /// <summary>The error for a connection whose seat another connection has taken over.</summary>
    public const string SeatTakenMessage = "This seat is open on another screen.";

    private GameNight RequireNight(Room room) =>
        games.TryGetNight(room, out GameNight? night) && night is not null
            ? night
            : throw new HubException("The game has not started.");

    private IGameEngine RequireEngine(Room room) =>
        games.TryGetEngine(room, out IGameEngine? engine) && engine is not null
            ? engine
            : throw new HubException("The game has not started.");

    /// <summary>The running game, when it is the game a call belongs to or it has the capability the call needs.</summary>
    private T RequireEngine<T>(Room room) where T : class =>
        RequireEngine(room) as T ?? throw new HubException("That is not part of this game.");

    private static void Throw(string? error)
    {
        if (error is not null) throw new HubException(error);
    }

    private static void Throw(ActResult result)
    {
        if (!result.Ok) throw new HubException(result.Message);
    }
}
