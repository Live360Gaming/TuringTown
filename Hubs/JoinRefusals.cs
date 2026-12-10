namespace TuringTown.Hubs;

/// <summary>
/// The hub's answers to a join that mean the room or seat is gone for good. The client matches these exact messages
/// (FINAL_JOIN_ERRORS in game/src/core/gameHub.js) to stop reconnecting, so a wording change here must be made there
/// too; <c>JoinRefusalTests</c> fails until both agree.
/// </summary>
public static class JoinRefusals
{
    public const string RoomNotFound = "Room not found.";
    public const string InvalidPlayer = "Invalid player.";
    public const string InvalidHostToken = "Invalid host token.";

    public static IReadOnlyList<string> All { get; } = [RoomNotFound, InvalidPlayer, InvalidHostToken];
}
