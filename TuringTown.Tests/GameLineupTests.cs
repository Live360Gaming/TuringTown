using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The games the host picks in the lobby (the AI's order, a custom order or one game) and the player limits that
/// follow from them. The night's side of it (no Planning, the optional Finale) is in <see cref="GameNightTests"/>.
/// </summary>
public class GameLineupTests
{
    private static readonly LobbyGame Big = new("big", "Big", 2, 6);
    private static readonly LobbyGame Small = new("small", "Small", 2, 3);
    private static readonly LobbyGame Crowd = new("crowd", "Crowd", 4, 6);

    private static Room RoomWith(int humans, params LobbyGame[] games)
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 5, MinPlayers = 2 }, games);
        for (int i = 0; i < humans; i++) Assert.True(room.TryAddPlayer(out _, out _));
        return room;
    }

    [Fact]
    public void With_no_games_picked_the_limits_fit_every_game_and_the_server()
    {
        RoomSnapshot room = RoomWith(0, Big, Small).GetSnapshot();

        Assert.Empty(room.Settings.Games);
        Assert.True(room.Settings.FinalReveal);
        Assert.Equal((2, 3), (room.MinPlayers, room.ServerMaxPlayers));
        Assert.Equal(3, room.Settings.MaxPlayers);
        Assert.Equal([Big, Small], room.AvailableGames);
    }

    [Fact]
    public void The_limits_follow_the_games_picked_and_a_room_at_its_maximum_follows_them()
    {
        Room room = RoomWith(2, Big, Small);

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["big"]));
        RoomSnapshot big = room.GetSnapshot();
        Assert.Equal(["big"], big.Settings.Games);
        Assert.Equal((2, 5), (big.MinPlayers, big.ServerMaxPlayers)); // the server's 5, not the game's 6
        Assert.Equal(5, big.Settings.MaxPlayers);

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(4, null));
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["small", "big"]));
        Assert.Equal(3, room.GetSnapshot().Settings.MaxPlayers); // clamped to Small's 3

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, []));
        Assert.Empty(room.GetSnapshot().Settings.Games);
    }

    [Fact]
    public void A_game_needing_more_players_raises_the_minimum_to_start()
    {
        Room room = RoomWith(3, Big, Crowd);
        foreach (PlayerSeat p in room.GetSeats()) room.TrySetReady(p.Id, true);

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["crowd"]));
        Assert.Equal(4, room.GetSnapshot().MinPlayers);
        Assert.Equal(RoomStartError.NotEnoughPlayers, room.TryStart(_ => 1));

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["big"]));
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
    }

    [Fact]
    public void A_pick_that_cannot_be_played_is_refused_and_changes_nothing()
    {
        Room room = RoomWith(3, Big, Small, Crowd);

        Assert.Equal(RoomSettingsError.UnknownGame, room.TryUpdateSettings(null, null, ["nope"]));
        Assert.Equal(RoomSettingsError.UnknownGame, room.TryUpdateSettings(null, null, ["big", "big"]));
        Assert.Equal(RoomSettingsError.GamesDoNotFit, room.TryUpdateSettings(null, null, ["small", "crowd"]));
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["small"]));
        Assert.True(room.TryAddPlayer(out _, out _) is false); // Small allows 3, and 3 have joined

        // Players who joined while a bigger game was picked keep their seats: the smaller game cannot be picked.
        room = RoomWith(0, Big, Small);
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["big"]));
        for (int i = 0; i < 4; i++) Assert.True(room.TryAddPlayer(out _, out _));
        Assert.Equal(RoomSettingsError.TooManyPlayersForGames, room.TryUpdateSettings(null, null, ["small"]));
        Assert.Equal(RoomSettingsError.TooManyPlayersForGames, room.TryUpdateSettings(null, null, []));
        Assert.Equal(["big"], room.GetSnapshot().Settings.Games);
    }

    [Fact]
    public void The_final_reveal_is_a_setting_of_its_own()
    {
        Room room = RoomWith(2, Big);
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, ["big"], finalReveal: false));
        Assert.False(room.GetSnapshot().Settings.FinalReveal);

        // Changing something else keeps it.
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, true));
        Assert.Equal(["big"], room.GetSnapshot().Settings.Games);
        Assert.False(room.GetSnapshot().Settings.FinalReveal);
    }

    [Fact]
    public void The_saboteur_is_off_by_default_and_a_setting_of_its_own()
    {
        Room room = RoomWith(2, Big);
        Assert.Equal(SaboteurMode.Off, room.GetSnapshot().Settings.Saboteur);

        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, null, saboteur: SaboteurMode.AiDecides));
        Assert.Equal(SaboteurMode.AiDecides, room.GetSnapshot().Settings.Saboteur);

        // Changing something else keeps it.
        Assert.Equal(RoomSettingsError.None, room.TryUpdateSettings(null, false, ["big"]));
        Assert.Equal(SaboteurMode.AiDecides, room.GetSnapshot().Settings.Saboteur);

        // Like every setting, it is locked once the night has started.
        foreach (PlayerSeat p in room.GetSeats()) room.TrySetReady(p.Id, true);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        Assert.Equal(RoomSettingsError.NotInLobby, room.TryUpdateSettings(null, null, saboteur: SaboteurMode.Off));
        Assert.Equal(SaboteurMode.AiDecides, room.GetSnapshot().Settings.Saboteur);
    }

    [Fact]
    public async Task The_host_picks_the_games_through_the_settings_endpoint()
    {
        await using WebApplicationFactory<Program> app = new();
        HttpClient http = app.CreateClient();
        JsonElement created = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = created.GetProperty("roomCode").GetString()!;
        string token = created.GetProperty("hostToken").GetString()!;

        string[] offered = created.GetProperty("state").GetProperty("availableGames").EnumerateArray()
            .Select(g => g.GetProperty("id").GetString()!).ToArray();
        Assert.Equal([TuringTownModule.Id, WittyBitsModule.Id, ShoutOutModule.Id], offered);

        async Task<HttpResponseMessage> PutAsync(object body, string? hostToken)
        {
            using HttpRequestMessage put = new(HttpMethod.Put, $"/api/room/{code}/settings") { Content = JsonContent.Create(body) };
            if (hostToken is not null) put.Headers.Add("X-Host-Token", hostToken);
            return await http.SendAsync(put);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(new { games = new[] { ShoutOutModule.Id } }, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(new { games = new[] { "not-a-game" } }, token)).StatusCode);

        HttpResponseMessage ok = await PutAsync(new { games = new[] { ShoutOutModule.Id }, finalReveal = false }, token);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        JsonElement settings = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("settings");
        Assert.Equal([ShoutOutModule.Id], settings.GetProperty("games").EnumerateArray().Select(g => g.GetString()));
        Assert.False(settings.GetProperty("finalReveal").GetBoolean());
        Assert.Equal("Off", settings.GetProperty("saboteur").GetString());

        ok = await PutAsync(new { saboteur = "AiDecides" }, token);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        settings = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("settings");
        Assert.Equal("AiDecides", settings.GetProperty("saboteur").GetString());
        Assert.False(settings.GetProperty("finalReveal").GetBoolean()); // the other settings are kept
    }
}
