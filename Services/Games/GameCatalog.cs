using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// Every game registered on the server (one <see cref="IGameModule"/> each), joined with its definition
/// (<see cref="GameDefinitions"/>). It decides the seats of a night and lists the games a night may play.
/// </summary>
public sealed class GameCatalog
{
    private readonly IReadOnlyList<IGameModule> _modules;
    private readonly GameDefinitions _definitions;

    public GameCatalog(IEnumerable<IGameModule> modules, GameDefinitions definitions)
    {
        _modules = modules.ToArray();
        _definitions = definitions;

        if (_modules.Count == 0) throw new InvalidOperationException("No game is registered. Add one with AddGames.");
        if (_modules.GroupBy(m => m.GameId, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"The game \"{twice.Key}\" is registered twice.");
        if (_modules.FirstOrDefault(m => definitions.Find(m.GameId) is not { Planner.Length: > 0 }) is { } missing)
            throw new InvalidOperationException(
                $"The game \"{missing.GameId}\" has no game.json with a \"name\" and a \"planner\" description (game/src/minigames/{missing.GameId}/data/game.json).");
    }

    /// <summary>Every registered game, enabled or not.</summary>
    public IReadOnlyList<IGameModule> Modules => _modules;

    /// <summary>
    /// The bots a night seats for <paramref name="humans"/> humans: enough for every registered game, so the planner can
    /// pick any order and a game switched off in its data does not change the seats.
    /// </summary>
    public int BotCountFor(int humans) => BotCountFor(_modules.Select(m => m.Seats), humans);

    /// <summary>The most seats (humans plus bots) a room of up to <paramref name="maxHumans"/> humans can fill.</summary>
    public int SeatsFor(int maxHumans) => SeatsFor(_modules.Select(m => m.Seats), maxHumans);

    public static int BotCountFor(IEnumerable<SeatRules> rules, int humans) => rules.Select(r => r.BotsFor(humans)).DefaultIfEmpty(0).Max();

    public static int SeatsFor(IEnumerable<SeatRules> rules, int maxHumans)
    {
        SeatRules[] all = rules.ToArray();
        return Enumerable.Range(1, Math.Max(1, maxHumans)).Max(humans => humans + BotCountFor(all, humans));
    }

    /// <summary>How the planner sees a game: its title and blurb from its game.json.</summary>
    public PlannableGame InfoFor(IGameModule module)
    {
        GameDefinition definition = _definitions.Find(module.GameId)!;
        return new PlannableGame(module.GameId, definition.Name, definition.Planner!);
    }

    /// <summary>The games the host can pick in the lobby (the enabled ones), with the humans each allows (its game.json).</summary>
    public IReadOnlyList<LobbyGame> LobbyGames() =>
        _modules.Where(m => _definitions.IsEnabled(m.GameId))
            .Select(m => _definitions.Find(m.GameId)!)
            .Select(d => new LobbyGame(d.Id, d.Name, d.MinPlayers ?? 1, d.MaxPlayers ?? int.MaxValue))
            .ToArray();

    /// <summary>The games a night may play (the enabled ones), each making a fresh engine on the night's context.</summary>
    public IReadOnlyList<NightGameEntry> EntriesFor(GameContext context) =>
        _modules.Where(m => _definitions.IsEnabled(m.GameId))
            .Select(m => new NightGameEntry(InfoFor(m), () => m.Create(context)))
            .ToArray();
}
