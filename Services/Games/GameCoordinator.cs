using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// Starts game nights and keeps track of the night running in each room.
/// </summary>
public sealed class GameCoordinator(
    NightAiSelector ai,
    AiAgent<IGameNightPlanner> planner,
    GameCatalog catalog,
    IRoomBroadcaster broadcaster,
    TimeProvider time,
    IOptions<GameNightOptions> night,
    ILoggerFactory loggerFactory,
    IRandomSource random)
{
    private readonly ConcurrentDictionary<RoomCode, GameNight> _nights = new();
    private readonly ConcurrentDictionary<GameNight, IDisposable> _leases = new();

    /// <summary>
    /// Moves the room out of the lobby, seats the bots and starts the night.
    /// </summary>
    public RoomStartError StartGame(Room room)
    {
        RoomStartError error = room.TryStart(catalog.BotCountFor);
        if (error != RoomStartError.None) return error;

        NightAi? nightAi = null;
        try
        {
            // The real AI while the limits allow, the scripted bots otherwise. The choice is made once, for the whole night.
            nightAi = ai.Select();

            NightContext context = new() { UsesAi = nightAi.UsesAi };
            // Every enabled game a night can play (see GameCatalog), each making a fresh engine on the night's AI.
            IReadOnlyList<NightGameEntry> games = catalog.EntriesFor(new GameContext(room, nightAi, context));
            GameNight gameNight = new(room, games, planner.For(nightAi), broadcaster, time, night.Value.Clone(),
                loggerFactory.CreateLogger<GameNight>(), finished => Finished(room, finished), context, LineupFor(room, games), random);

            if (nightAi.Lease is not null) _leases[gameNight] = nightAi.Lease;
            _nights[room.Code] = gameNight;
            gameNight.Start();
            // Closed while this was set up, after RoomCloser's StopGame looked for a night: stop it here instead, or it would
            // play on in a room nobody can reach.
            if (room.IsClosed) gameNight.Cancel();
            return RoomStartError.None;
        }
        catch (Exception ex)
        {
            // Nothing is running yet: put the room back in the lobby (the bots leave) so it is not stuck out of it.
            loggerFactory.CreateLogger<GameCoordinator>().LogError(ex, "Room {Room}: the night could not be set up", room.Code);
            nightAi?.Lease?.Dispose();
            room.ResetToLobby();
            return RoomStartError.SetupFailed;
        }
    }

    /// <summary>The games the host picked, in order, or null when the AI picks the order (see <see cref="RoomSettings.Games"/>).</summary>
    private static NightLineup? LineupFor(Room room, IReadOnlyList<NightGameEntry> games)
    {
        RoomSettings settings = room.GetSnapshot().Settings;
        NightGameEntry[] order = settings.Games
            .Select(id => games.FirstOrDefault(g => g.Info.GameId == id))
            .OfType<NightGameEntry>()
            .ToArray();
        return order.Length > 0 ? new NightLineup(order, settings.FinalReveal) : null;
    }

    public bool TryGetNight(Room room, out GameNight? gameNight) => _nights.TryGetValue(room.Code, out gameNight);

    /// <summary>The engine of the game being played in the room, if one is.</summary>
    public bool TryGetEngine(Room room, out IGameEngine? engine)
    {
        engine = _nights.TryGetValue(room.Code, out GameNight? n) ? n.Current : null;
        return engine is not null;
    }

    /// <summary>
    /// Stops the room's night, if one is running.
    /// </summary>
    public void StopGame(Room room)
    {
        if (_nights.TryGetValue(room.Code, out GameNight? gameNight)) gameNight.Cancel();
    }

    private void Finished(Room room, GameNight gameNight)
    {
        _nights.TryRemove(new KeyValuePair<RoomCode, GameNight>(room.Code, gameNight));
        RoomCleanup.ClearAwaySeatsAfterNight(room, time, broadcaster, loggerFactory.CreateLogger<GameCoordinator>());
        if (_leases.TryRemove(gameNight, out IDisposable? lease)) lease.Dispose();
        gameNight.Dispose();
    }
}
