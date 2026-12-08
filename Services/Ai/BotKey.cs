using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <summary>
/// Identifies one bot in one game, so each bot has its own memory and nothing is shared between two bots. It is only
/// a storage key: it is never put into a prompt and never sent to a client.
/// </summary>
public readonly record struct BotKey(Guid GameId, Guid BotId);

public readonly record struct OptionCount(string Option, int Count);

/// <summary>How many humans' era answers point to <paramref name="Era"/> (see <see cref="Eras"/>).</summary>
public readonly record struct EraCount(string Era, int Count);
