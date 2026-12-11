using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>
/// Picks the Finale's awards from what the games offered (<see cref="GameResult.Accolades"/>): the night's top scorer
/// first, then the other awards in the order the games offered them, each to its best candidate who has no award yet,
/// so one player never takes them all. Ties go to the earlier alias, so every screen agrees.
/// </summary>
public static class Superlatives
{
    public const int Max = 4;
    public const string Mvp = "Player of the night";

    public static IReadOnlyList<Superlative> Pick(IReadOnlyList<Accolade> accolades, IReadOnlyList<Standing> standings, int max = Max)
    {
        Dictionary<Guid, string> aliases = standings.ToDictionary(s => s.PlayerId, s => s.Alias);
        List<Superlative> picked = [];
        HashSet<Guid> awarded = [];

        Standing? top = standings.Where(s => s.Points > 0).OrderByDescending(s => s.Points).ThenBy(s => s.Alias, StringComparer.Ordinal)
            .Cast<Standing?>().FirstOrDefault();
        if (top is { } mvp && max > 0)
        {
            picked.Add(new Superlative(Mvp, $"{mvp.Points:N0} points", mvp.PlayerId, mvp.Alias));
            awarded.Add(mvp.PlayerId);
        }

        foreach (IGrouping<string, Accolade> award in accolades.GroupBy(a => a.Title))
        {
            if (picked.Count >= max) break;
            Accolade? best = award.Where(a => !awarded.Contains(a.PlayerId) && aliases.ContainsKey(a.PlayerId))
                .OrderByDescending(a => a.Score).ThenBy(a => aliases[a.PlayerId], StringComparer.Ordinal).FirstOrDefault();
            if (best is null) continue;
            picked.Add(new Superlative(best.Title, best.Reason, best.PlayerId, aliases[best.PlayerId]));
            awarded.Add(best.PlayerId);
        }
        return picked;
    }
}
