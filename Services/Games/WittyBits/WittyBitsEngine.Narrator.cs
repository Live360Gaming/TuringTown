using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

// The narrator: a line about the room's favourite answer, on the TV with the result. It is written while the room votes and
// nothing ever waits for it.
public sealed partial class WittyBitsEngine
{
    /// <summary>The longest line of the narrator's own. A canned one may be longer: it quotes the whole answer.</summary>
    private const int QuipMaxLength = 120;
    private const int CannedQuipMaxLength = 160;

    // Guarded by _gate: the lines being written, by prompt id (each by author), and those shown this game.
    private readonly Dictionary<string, Task<IReadOnlyDictionary<Guid, string>>> _quips = [];
    private readonly List<string> _said = [];

    /// <summary>
    /// Starts writing the lines for a prompt's answers, once. Call only after its Writing stage, when no answer can change.
    /// </summary>
    private void StartQuips(WittyAssignment assignment)
    {
        if (!_opt.Narrator) return;
        lock (_gate)
        {
            if (_quips.ContainsKey(assignment.PromptId)) return;
            // Ids of its own, so that nothing the narrator writes can point at a card on the TV.
            (string Id, Guid Author, string Text)[] answers = assignment.PlayerIds
                .Where(p => _answers.ContainsKey((assignment.PromptId, p)))
                .Select((p, i) => ((i + 1).ToString(), p, _answers[(assignment.PromptId, p)])).ToArray();
            // Without a vote there is no favourite.
            if (answers.Length < 2) return;
            WittyNarratorRequest request = new(_gameId, assignment.Text, answers.Select(a => new WittyEntry(a.Id, a.Text, false)).ToArray(),
                _said.ToArray(), QuipMaxLength, _room.ContentPolicy);
            _quips[assignment.PromptId] = WriteQuipsAsync(request, answers.ToDictionary(a => a.Id, a => a.Author));
        }
    }

    private async Task<IReadOnlyDictionary<Guid, string>> WriteQuipsAsync(WittyNarratorRequest request, IReadOnlyDictionary<string, Guid> authors)
    {
        Dictionary<Guid, string> usable = [];
        try
        {
            // Off the caller's lock: a narrator that answers at once would otherwise run under it.
            await Task.Yield();
            IReadOnlyDictionary<string, string> lines = await _narrator.WriteAsync(request, _cts.Token);
            foreach ((string id, string line) in lines)
                if (authors.TryGetValue(id, out Guid author) && await UsableQuipAsync(line, request.MaxLength) is { } clean)
                    usable[author] = clean;
        }
        catch (OperationCanceledException)
        {
            // The room was closed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Room {Room}: the Witty Bits narrator failed", _room.Code);
        }
        return usable;
    }

    private async Task<string?> UsableQuipAsync(string? line, int maxLength) =>
        NarratorGuard.Check(line, maxLength, _room.GetSeats().Select(s => s.Alias).ToArray()) is { } clean
        && await _contentFilter.IsAllowedAsync(clean, _room.ContentPolicy, _cts.Token) ? clean : null;

    /// <summary>
    /// The line for the answer the room liked most (one of them, in a tie), or null: nobody voted, or there is nothing to say.
    /// A line that is not ready is not waited for; now and then a canned remark takes its place.
    /// </summary>
    private async Task<string?> QuipAsync(string promptId, IReadOnlyList<WittyEntryResult> results)
    {
        if (!_opt.Narrator) return null;
        int best = results.Max(r => r.Votes);
        if (best == 0) return null;
        WittyEntryResult favourite = _random.Pick(results.Where(r => r.Votes == best).ToArray());

        Task<IReadOnlyDictionary<Guid, string>>? writing;
        string[] said;
        lock (_gate)
        {
            _quips.TryGetValue(promptId, out writing);
            said = _said.ToArray();
        }

        string? quip = writing is { IsCompletedSuccessfully: true } && writing.Result.TryGetValue(favourite.AuthorId, out string? line)
            && !said.Contains(line, StringComparer.OrdinalIgnoreCase) ? line : null;
        if (quip is null && _random.NextDouble() * 100 < _opt.CannedQuipPercent)
            // The answer itself was checked when it was sent, so this cannot be refused for it; the guard still keeps out
            // an alias and anything about who wrote it.
            quip = NarratorGuard.Check(CannedQuips.For(favourite.Text, said, _random), CannedQuipMaxLength, _room.GetSeats().Select(s => s.Alias).ToArray());
        if (quip is null) return null;

        lock (_gate) _said.Add(quip);
        return quip;
    }
}
