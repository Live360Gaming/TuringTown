using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using TuringTown.Hubs;
using TuringTown.Models;

namespace TuringTown.Tests;

/// <summary>
/// Who may call what, and the exact answer a refused call gets, over real connections: the night's hub methods, and the
/// games' actions through Act.
/// </summary>
public partial class HubIntegrationTests
{
    /// <summary>The call must fail with a hub error whose readable part is exactly <paramref name="message"/>.</summary>
    private static async Task RefusedAsync(Func<Task> call, string message)
    {
        HubException refused = await Assert.ThrowsAnyAsync<HubException>(call);
        Assert.EndsWith(message, refused.Message);
    }

    [Fact]
    public async Task Every_caller_is_checked_before_a_call_reaches_a_game_and_refusals_keep_their_words()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;
        string hostToken = room.GetProperty("hostToken").GetString()!;
        Joined[] joined = new Joined[2];
        for (int i = 0; i < 2; i++)
        {
            JsonElement r = await (await http.PostAsJsonAsync("/api/room/join", new { roomCode = code })).Content.ReadFromJsonAsync<JsonElement>();
            joined[i] = new Joined(r.GetProperty("roomCode").GetString()!, r.GetProperty("playerId").GetGuid(), r.GetProperty("playerToken").GetString()!,
                r.GetProperty("characterId").GetString()!, r.GetProperty("alias").GetString()!, r.GetProperty("color").GetString()!);
        }

        // Turing Town on its own, so the night goes straight to its tutorial.
        using HttpRequestMessage put = new(HttpMethod.Put, $"/api/room/{code}/settings") { Content = JsonContent.Create(new { games = new[] { "turing-town" } }) };
        put.Headers.Add("X-Host-Token", hostToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(put)).StatusCode);

        await using Client host = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsHost", code, hostToken));
        await using Client leader = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await using Client other = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[1].PlayerId, joined[1].PlayerToken));
        await using Client stranger = await ConnectAsync(_ => Task.FromResult(default(JsonElement)));

        // ---- in the lobby
        await RefusedAsync(() => stranger.Connection.InvokeAsync<JsonElement>("Act",
            new ActRequest("turing-town", 0, "chat.send", JsonSerializer.SerializeToElement(new { text = "hi" }))), "Join the room first.");
        await RefusedAsync(() => host.GameAsync("SendChat", "hi"), "The game has not started.");
        await RefusedAsync(() => leader.GameAsync("SendChat", "hi"), "The game has not started.");
        await RefusedAsync(() => leader.Connection.InvokeAsync("ContinueNight", 0L), "The game has not started.");
        await RefusedAsync(() => leader.Connection.InvokeAsync("SetPaused", true), "Only the host can do that.");
        await RefusedAsync(() => other.Connection.InvokeAsync("TutorialDone"), "Only the host or the first player can do that.");
        await RefusedAsync(() => other.Connection.InvokeAsync("StartGame"), "Only the host or the first player can do that.");
        await RefusedAsync(() => stranger.Connection.InvokeAsync("StartGame"), "Only the host can do that.");

        await leader.Connection.InvokeAsync("SetReady", true);
        await other.Connection.InvokeAsync("SetReady", true);
        await host.Connection.InvokeAsync("StartGame");
        JsonElement tutorial = await leader.WaitForStageAsync("Tutorial", gameId: "turing-town");
        long stageSeq = tutorial.GetProperty("stageSeq").GetInt64();

        // ---- in Turing Town's tutorial
        await RefusedAsync(() => leader.Connection.InvokeAsync("StartGame"), "The game has already started.");
        // Another game's calls.
        await RefusedAsync(() => leader.GameAsync("Buzz"), "That is not part of this game.");
        await RefusedAsync(() => leader.GameAsync("SubmitWittyAnswer", "p1", "hi"), "That is not part of this game.");
        // An action another game also has goes to the running game's: Turing Town's vote, closed in the tutorial.
        await RefusedAsync(() => leader.GameAsync("CastWittyVote", "a"), "Voting is closed.");
        await RefusedAsync(() => leader.GameAsync("ShoutOutCategories", new[] { "x" }), "That is not part of this game.");
        // This game's calls, at the wrong time.
        await RefusedAsync(() => leader.GameAsync("CastVote", Guid.NewGuid()), "Voting is closed.");
        await RefusedAsync(() => leader.GameAsync("SendChat", "hi"), "Chat is closed right now.");
        // A host-only call from a player, and a leader call from someone else.
        await RefusedAsync(() => leader.Connection.InvokeAsync("TutorialStep", 1), "Only the host can do that.");
        await RefusedAsync(() => other.Connection.InvokeAsync("TutorialDone"), "Only the host or the first player can do that.");
        await RefusedAsync(() => host.Connection.InvokeAsync("TutorialStep", 1000), "That tutorial step does not exist.");
        // The night's continue: a screen that is over, and a screen with nothing to continue.
        await RefusedAsync(() => leader.Connection.InvokeAsync("ContinueNight", stageSeq - 1), "That part is already over.");
        await RefusedAsync(() => leader.Connection.InvokeAsync("ContinueNight", stageSeq), "There is nothing to continue right now.");

        // ---- the leader's phone comes back on a new connection: the old one can no longer act for the seat
        await using Client again = await ConnectAsync(c => c.InvokeAsync<JsonElement>("JoinAsPlayer", code, joined[0].PlayerId, joined[0].PlayerToken));
        await WaitUntilAsync(() => leader.SeatTaken == 1);
        await RefusedAsync(() => leader.GameAsync("SendChat", "hi"), GameHub.SeatTakenMessage);
        await RefusedAsync(() => leader.Connection.InvokeAsync("TutorialDone"), GameHub.SeatTakenMessage);
        await RefusedAsync(() => again.GameAsync("SendChat", "hi"), "Chat is closed right now.");

        await host.Connection.InvokeAsync("CloseRoom");
    }
}
