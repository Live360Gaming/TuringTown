using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Games;

namespace TuringTown.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class RoomController(RoomManager roomManager, IRoomBroadcaster broadcaster, TimeProvider time, IOptions<GameOptions> options,
    IContentFilter contentFilter, ILogger<RoomController> logger) : ControllerBase
{
    public const string HostTokenHeader = "X-Host-Token";

    private readonly record struct CreateRoomResp(string RoomCode, string HostToken, RoomSnapshot State);

    /// <summary>
    /// Creates a new Room with a random room code, the user calling this is the TV hosting the game.
    /// </summary>
    /// <returns></returns>
    [HttpPost("create")]
    [EnableRateLimiting(Program.RoomRateLimit)]
    public IActionResult CreateRoom()
    {
        // A room with a new random code (never one already in use).
        Room room = roomManager.CreateRoom();
        _ = RoomCleanup.RemoveUnclaimedRoomAsync(room, TimeSpan.FromSeconds(options.Value.HostClaimGraceSeconds), time, roomManager.Remove, logger);

        // Wrap the new code in the response
        return Ok(new CreateRoomResp(room.Code.ToString(), room.HostToken, room.GetSnapshot()));
    }

    /// <param name="Name">The player's own name (optional). It is not in any answer: the room sees it at the night's Finale only.</param>
    public readonly record struct JoinRoomReq(string RoomCode, string? Name = null);

    private readonly record struct JoinRoomResp
    {
        public string? Error { get; init; }
        public string? Code { get; init; }
        public Guid? PlayerId { get; init; }
        public string? RoomCode { get; init; }
        public string? PlayerToken { get; init; }
        public string? CharacterId { get; init; }
        public string? Alias { get; init; }
        public string? Color { get; init; }
    }

    /// <summary>
    /// Adds a player to a room, it's the client responsibility to follow up with a connection.
    /// </summary>
    /// <param name="req"></param>
    /// <returns></returns>
    [HttpPost("join")]
    [EnableRateLimiting(Program.RoomRateLimit)]
    public async Task<IActionResult> JoinRoom([FromBody] JoinRoomReq req)
    {
        // Parse the room code
        if (!RoomCode.TryFromString(req.RoomCode, out RoomCode roomCode))
        {
            return BadRequest(new JoinRoomResp
            {
                Error = "Failed to parse room code.",
                Code = "invalid_code"
            });
        }

        // Get the room, joining never creates one.
        if (!roomManager.TryGetRoom(roomCode, out Room? room) || room is null)
        {
            return NotFound(new JoinRoomResp
            {
                Error = "Room not found.",
                Code = "room_not_found"
            });
        }

        if (!PlayerName.TryRead(req.Name, out string? name)
            || (name is not null && !await contentFilter.IsAllowedAsync(name, room.ContentPolicy, HttpContext.RequestAborted)))
        {
            return BadRequest(new JoinRoomResp
            {
                Error = $"Pick another name (at most {PlayerName.MaxLength} letters), or leave it empty.",
                Code = "invalid_name"
            });
        }

        // Add the new player, the room enforces the player limit and phase.
        if (!room.TryAddPlayer(out Player? player, out RoomJoinError joinError, name) || player is null)
        {
            return Conflict(joinError == RoomJoinError.RoomFull
                ? new JoinRoomResp {Error = "This room is full.", Code = "room_full"}
                : new JoinRoomResp {Error = "The game has already started.", Code = "game_started"});
        }

        // A join the phone never follows up with a connection must not hold a seat (and block Start) for ever.
        _ = RoomCleanup.RemoveSeatAfterGraceAsync(room, player.Id, disconnectCount: 0, TimeSpan.FromSeconds(options.Value.JoinConnectGraceSeconds), time, broadcaster, logger);

        // Return the player id to the client.
        return Ok(new JoinRoomResp
        {
            PlayerId = player.Id,
            RoomCode = room.Code.ToString(),
            PlayerToken = player.Token,
            CharacterId = player.CharacterId,
            Alias = player.Alias,
            Color = player.Color
        });
    }

    /// <summary>
    /// Current room state (phase, player count, settings). Screens get it from the hub (<c>RoomChanged</c> and the
    /// join result); this stays for tools and tests.
    /// </summary>
    [EnableRateLimiting(Program.RoomRateLimit)]
    [HttpGet("{code}")]
    public IActionResult GetRoom(string code)
    {
        if (!RoomCode.TryFromString(code, out RoomCode roomCode))
            return BadRequest(new {Error = "Failed to parse room code."});

        if (!roomManager.TryGetRoom(roomCode, out Room? room) || room is null)
            return NotFound(new {Error = "Room not found."});

        return Ok(room.GetSnapshot());
    }

    /// <param name="Games">The games to play, in order (empty: the AI picks); null leaves them as they are.</param>
    /// <param name="FinalReveal">For a single game: whether the night's Finale follows it.</param>
    /// <param name="Saboteur">Whether a human may secretly play for the AI side tonight; null leaves it as it is.</param>
    public readonly record struct UpdateSettingsReq(int? MaxPlayers, bool? FamilyFriendly, string[]? Games = null, bool? FinalReveal = null,
        SaboteurMode? Saboteur = null);

    /// <summary>
    /// Changes session settings, including which games to play. Host only (X-Host-Token header), lobby only.
    /// </summary>
    [HttpPut("{code}/settings")]
    public async Task<IActionResult> UpdateSettings(string code, [FromBody] UpdateSettingsReq req)
    {
        if (!RoomCode.TryFromString(code, out RoomCode roomCode))
            return BadRequest(new {Error = "Failed to parse room code."});

        if (!roomManager.TryGetRoom(roomCode, out Room? room) || room is null)
            return NotFound(new {Error = "Room not found."});

        if (!room.IsHost(Request.Headers[HostTokenHeader].FirstOrDefault()))
            return StatusCode(StatusCodes.Status403Forbidden, new {Error = "Only the host can change settings."});

        string? error = room.TryUpdateSettings(req.MaxPlayers, req.FamilyFriendly, req.Games, req.FinalReveal, req.Saboteur) switch
        {
            RoomSettingsError.None => null,
            RoomSettingsError.NotInLobby => "Settings are locked once the game has started.",
            RoomSettingsError.BelowMinimum => "That is below the minimum number of players.",
            RoomSettingsError.AboveServerMaximum => "That is above the most players this room's games allow.",
            RoomSettingsError.BelowPlayerCount => "The limit cannot be lower than the number of players already in the room.",
            RoomSettingsError.UnknownGame => "Pick each game once, from the games shown.",
            RoomSettingsError.GamesDoNotFit => "Those games cannot be played with the same number of players.",
            RoomSettingsError.TooManyPlayersForGames => "Too many players have joined for that game.",
            _ => "Invalid settings."
        };

        if (error is not null) return Conflict(new {Error = error});

        // Every screen in the room (the TV, its settings overlay and the phones) follows the change.
        await broadcaster.RoomChanged(room);
        return Ok(room.GetSnapshot());
    }
}
