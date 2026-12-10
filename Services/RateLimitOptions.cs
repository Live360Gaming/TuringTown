using System.ComponentModel.DataAnnotations;

namespace TuringTown.Services;

/// <summary>
/// The "RateLimits" section: how often one client address may create or join rooms, so a script cannot spin up rooms (and
/// games on the real AI) without end.
/// </summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>Requests one address may make in a minute. At least 1: a limit of 0 would refuse every room.</summary>
    [Range(1, int.MaxValue)]
    public int RoomRequestsPerMinute { get; set; } = 60;
}
