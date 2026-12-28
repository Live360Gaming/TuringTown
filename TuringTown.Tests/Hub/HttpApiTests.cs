using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using TuringTown.Models;

namespace TuringTown.Tests;

/// <summary>The HTTP side a client meets before the hub: room codes, joining, the config and the cache headers.</summary>
public class HttpApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public HttpApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    // ---------------------------------------------------------------- room codes

    [Fact]
    public void A_room_code_reads_back_as_itself_however_it_is_typed()
    {
        RoomCode code = RoomCode.CreateRandomRoomCode();
        string shown = code.ToString();

        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", shown);
        foreach (string typed in new[] { shown, shown.ToLowerInvariant(), shown.Replace("-", ""), $" {shown[..4]} {shown[5..]} " })
        {
            Assert.True(RoomCode.TryFromString(typed, out RoomCode read), typed);
            Assert.Equal(code, read);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCD")]
    [InlineData("ABCD-EF01-23")]
    [InlineData("WXYZ-WXYZ")]
    public void A_code_that_is_not_eight_hex_digits_is_refused(string typed) =>
        Assert.False(RoomCode.TryFromString(typed, out _));

    // ---------------------------------------------------------------- joining over HTTP

    private static async Task<(HttpStatusCode Status, string? Code)> JoinAsync(HttpClient http, string roomCode)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync("/api/room/join", new { roomCode });
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (response.StatusCode, body.TryGetProperty("code", out JsonElement code) ? code.GetString() : null);
    }

    [Fact]
    public async Task A_join_with_a_bad_or_unknown_code_is_refused_with_its_reason()
    {
        HttpClient http = _factory.CreateClient();

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_code"), await JoinAsync(http, "not a code"));
        Assert.Equal((HttpStatusCode.NotFound, "room_not_found"), await JoinAsync(http, RoomCode.CreateRandomRoomCode().ToString()));
    }

    [Fact]
    public async Task A_name_is_optional_and_never_echoed_and_a_bad_one_takes_no_seat()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string roomCode = room.GetProperty("roomCode").GetString()!;

        using HttpResponseMessage refused = await http.PostAsJsonAsync("/api/room/join", new { roomCode, name = "me@example.com" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("invalid_name", await refused.Content.ReadAsStringAsync());

        using HttpResponseMessage joined = await http.PostAsJsonAsync("/api/room/join", new { roomCode, name = "Zebediah" });
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.DoesNotContain("Zebediah", await joined.Content.ReadAsStringAsync());

        string snapshot = await http.GetStringAsync($"/api/room/{roomCode}");
        Assert.DoesNotContain("Zebediah", snapshot);
        Assert.Equal(1, JsonDocument.Parse(snapshot).RootElement.GetProperty("playerCount").GetInt32());
    }

    [Fact]
    public async Task A_full_room_refuses_the_next_player()
    {
        HttpClient http = _factory.CreateClient();
        JsonElement room = await (await http.PostAsync("/api/room/create", null)).Content.ReadFromJsonAsync<JsonElement>();
        string code = room.GetProperty("roomCode").GetString()!;

        (HttpStatusCode Status, string? Code) last = default;
        for (int i = 0; i < 20 && last.Status != HttpStatusCode.Conflict; i++)
            last = await JoinAsync(http, code);

        Assert.Equal((HttpStatusCode.Conflict, "room_full"), last);
    }

    // ---------------------------------------------------------------- config and caching

    [Fact]
    public async Task The_config_names_the_season()
    {
        JsonElement config = await _factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/config");

        Assert.Contains(config.GetProperty("season").GetString(), new[] { "default", "christmas" });
        // Whether a real model writes, as a plain yes or no, and nothing else about it. The tests run offline.
        Assert.False(config.GetProperty("ai").GetBoolean());
        Assert.Equal(["ai", "season"], config.EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task A_request_that_changes_something_is_never_cached()
    {
        using HttpResponseMessage post = await _factory.CreateClient().PostAsync("/api/room/create", null);

        Assert.True(post.Headers.CacheControl?.NoStore, "a POST must be sent with no-store");
        Assert.Contains("no-cache", post.Headers.Pragma.ToString());
    }

    [Theory]
    [InlineData("/index.html", "no-cache")]
    [InlineData("/", "no-cache")]
    [InlineData("/version.json", "no-cache")]
    [InlineData("/style.css", "no-cache")]
    [InlineData("/assets/seasons/christmas/manifest.json", "no-cache")]
    [InlineData("/assets/index-S1kYv9i6.js", "public, max-age=31536000, immutable")]
    [InlineData("/assets/index-Ab_c-123.css", "public, max-age=31536000, immutable")]
    [InlineData("/assets/background.jpg", "public, max-age=3600")]
    [InlineData("/assets/characters/character_07.png", "public, max-age=3600")]
    [InlineData("/audio/turing-town/music/turingtown_lobby.mp3", "public, max-age=3600")]
    [InlineData("/fonts/bungee-400.woff2", "public, max-age=3600")]
    public void Only_the_hashed_bundle_is_cached_for_good_and_the_page_is_always_checked(string path, string expected) =>
        Assert.Equal(expected, Program.StaticCacheControl(path));

    [Fact]
    public async Task Api_replies_are_never_compressed()
    {
        HttpClient http = _factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/room/create");
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");
        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Empty(response.Content.Headers.ContentEncoding);
    }
}
