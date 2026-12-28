using System.Diagnostics.CodeAnalysis;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// The game night's shared memory: for the AI team (see <see cref="TeamContext"/>) and between games. The night writes
/// the plan and the score; games publish the facts declared in <see cref="NightFacts"/> (public highlights, the room's
/// eras); every bot request carries a <see cref="Snapshot"/>, which holds only <see cref="FactPrivacy.TeamContext"/>
/// facts. Thread-safe.
///
/// Bots regenerate for each game (their per-game memory is cleared), but this lasts the whole night.
/// </summary>
public sealed class NightContext
{
    public const int MaxHighlights = 16;
    public const int MaxHighlightLength = 200;

    private readonly object _gate = new();
    private readonly Dictionary<string, object> _facts = [];
    private IReadOnlyList<string> _games = [];
    private string? _current;
    private int _number;
    private TeamScore? _score;
    private IReadOnlyList<PlayerNote> _players = [];

    /// <summary>Whether the night runs on the real AI (see <see cref="NightAi"/>). Server only: no request or screen is told.</summary>
    public bool UsesAi { get; init; }

    /// <summary>Publishes a <see cref="FactMerge.Replace"/> fact: the last write of the night wins.</summary>
    public void Set<T>(NightFact<T> fact, T value) where T : notnull
    {
        if (fact.Merge != FactMerge.Replace) throw new InvalidOperationException($"The fact {fact} is added to, not set.");
        lock (_gate)
            _facts[fact.Key] = value;
    }

    /// <summary>Adds an item to an <see cref="FactMerge.Append"/> fact; the oldest drop off past its limit.</summary>
    public void Add<T>(NightFact<T> fact, T item) where T : notnull
    {
        if (fact.Merge != FactMerge.Append) throw new InvalidOperationException($"The fact {fact} is set, not added to.");
        lock (_gate)
        {
            if (!_facts.TryGetValue(fact.Key, out object? stored)) _facts[fact.Key] = stored = new List<T>();
            List<T> items = (List<T>)stored;
            items.Add(item);
            if (items.Count > fact.MaxItems) items.RemoveAt(0);
        }
    }

    /// <summary>
    /// A <see cref="FactMerge.Replace"/> fact, if a game has published it tonight. A reader must work without it: the game
    /// that publishes it may not be played, or not yet.
    /// </summary>
    public bool TryGet<T>(NightFact<T> fact, [MaybeNullWhen(false)] out T value) where T : notnull
    {
        lock (_gate)
        {
            if (fact.Merge == FactMerge.Replace && _facts.TryGetValue(fact.Key, out object? stored))
            {
                value = (T)stored;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>A <see cref="FactMerge.Replace"/> fact, or <paramref name="fallback"/> when no game has published it.</summary>
    public T GetOrDefault<T>(NightFact<T> fact, T fallback) where T : notnull => TryGet(fact, out T? value) ? value : fallback;

    /// <summary>The items of an <see cref="FactMerge.Append"/> fact so far, oldest first (empty when there is none).</summary>
    public IReadOnlyList<T> Items<T>(NightFact<T> fact) where T : notnull
    {
        lock (_gate)
            return _facts.TryGetValue(fact.Key, out object? stored) && stored is List<T> items ? items.ToArray() : [];
    }

    public void SetPlan(IReadOnlyList<string> games)
    {
        lock (_gate)
            _games = games.ToArray();
    }

    public void StartGame(string title)
    {
        lock (_gate)
        {
            _current = title;
            _number++;
        }
    }

    /// <summary>The standings, and the team totals only when they are public (null hides them).</summary>
    public void SetScore(IReadOnlyList<Standing> standings, TeamTotals? publicTotals)
    {
        lock (_gate)
        {
            _players = standings.Select(s => new PlayerNote(s.Alias, s.Points)).ToArray();
            _score = publicTotals is { } t ? new TeamScore(t.Humans, t.Ai) : null;
        }
    }

    /// <summary>Something the whole room just saw. Player text is sanitised and capped; the oldest lines drop off.</summary>
    public void AddHighlight(string text)
    {
        string clean = PromptText.Sanitize(text.ReplaceLineEndings(" "), MaxHighlightLength).Trim();
        if (clean.Length == 0) return;
        Add(NightFacts.Highlights, clean);
    }

    public TeamContext Snapshot()
    {
        IReadOnlyList<string> highlights = Items(NightFacts.Highlights);
        lock (_gate)
            return new TeamContext(TeamContext.DefaultGoal, _games, _current, _number, _score, _players, highlights);
    }
}
