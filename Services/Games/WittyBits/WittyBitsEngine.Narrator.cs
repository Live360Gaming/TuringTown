using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

// The narrator: a line about the room's favourite answer, on the TV with the result. It is written, and read aloud when speech
// is on, while the room votes; the result waits only a moment for either.
public sealed partial class WittyBitsEngine
{
    /// <summary>The longest line of the narrator's own. A canned one may be longer: it quotes the whole answer.</summary>
    private const int QuipMaxLength = 120;

    // When the TV starts the line after the result comes up, at once or behind the sweep's gag (MatchupResult.js), and the
    // pause after it.
    private const int QuipStartMs = 1600;
    private const int QuipAfterGagStartMs = 6500;
    private const int AfterQuipMs = 1200;

    /// <summary>A line, and its clip while that is being made (null when nobody has asked for it yet).</summary>
    private readonly record struct QuipLine(string Text, Task<SpeechClip?>? Clip);

    // One line is read at a time: the service makes one at a time too, and a line waiting there would run out of time.
    private readonly SemaphoreSlim _reading = new(1);

    // Guarded by _gate: the lines being written, by prompt id (each by author), and those shown this game.
    private readonly Dictionary<string, Task<IReadOnlyDictionary<Guid, QuipLine>>> _quips = [];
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

    private async Task<IReadOnlyDictionary<Guid, QuipLine>> WriteQuipsAsync(WittyNarratorRequest request, IReadOnlyDictionary<string, Guid> authors)
    {
        Dictionary<Guid, QuipLine> usable = [];
        try
        {
            // Off the caller's lock: a narrator that answers at once would otherwise run under it.
            await Task.Yield();
            IReadOnlyDictionary<string, string> lines = await _narrator.WriteAsync(request, _cts.Token);
            foreach ((string id, string line) in lines)
                if (authors.TryGetValue(id, out Guid author)
                    && await UsableQuipAsync(line, request.Answers.First(a => a.Id == id).Text, request.MaxLength) is { } clean)
                    usable[author] = new QuipLine(clean, ReadQuipAsync(clean));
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

    private async Task<string?> UsableQuipAsync(string? line, string answer, int maxLength) =>
        NarratorGuard.Check(line, answer, maxLength, Aliases()) is { } clean
        && await _contentFilter.IsAllowedAsync(clean, _room.ContentPolicy, _cts.Token) ? clean : null;

    private string[] Aliases() => [.. _room.GetSeats().Select(s => s.Alias)];

    /// <summary>Gives a line that is still being written a moment to arrive, if there is a favourite to talk about.</summary>
    private async Task QuipReadyAsync(string promptId)
    {
        Task? writing;
        lock (_gate) writing = _votes.Count > 0 && _quips.TryGetValue(promptId, out Task<IReadOnlyDictionary<Guid, QuipLine>>? task) ? task : null;
        if (writing is { IsCompleted: false }) await _clock.WaitAsync(TimeSpan.FromMilliseconds(_opt.NarratorWaitMs), writing);
    }

    /// <summary>
    /// The line for the answer the room liked most (one of them, in a tie), or null: nobody voted, or there is nothing to say.
    /// When the narrator has none, now and then a canned remark takes its place.
    /// </summary>
    private (QuipLine Line, WittyEntryResult About)? Quip(string promptId, IReadOnlyList<WittyEntryResult> results)
    {
        if (!_opt.Narrator) return null;
        int best = results.Max(r => r.Votes);
        if (best == 0) return null;
        WittyEntryResult favourite = _random.Pick(results.Where(r => r.Votes == best).ToArray());

        Task<IReadOnlyDictionary<Guid, QuipLine>>? writing;
        string[] said;
        lock (_gate)
        {
            _quips.TryGetValue(promptId, out writing);
            said = _said.ToArray();
        }

        QuipLine? quip = writing is { IsCompletedSuccessfully: true } && writing.Result.TryGetValue(favourite.AuthorId, out QuipLine line)
            && !said.Contains(line.Text, StringComparer.OrdinalIgnoreCase) ? line : null;
        // A canned remark needs no more checks: the answer in it is on the TV already. It still never names a player.
        if (quip is null && _random.NextDouble() * 100 < _opt.CannedQuipPercent && !NarratorGuard.NamesAny(favourite.Text, Aliases())
            && CannedQuips.For(favourite.Text, said, _random) is { } canned)
            quip = new QuipLine(canned, null);
        if (quip is not { } chosen) return null;

        lock (_gate) _said.Add(chosen.Text);
        return (chosen, favourite);
    }

    /// <summary>Reads a line aloud, or gives null: speech is off, failed or was too slow, or the game is over.</summary>
    private async Task<SpeechClip?> ReadQuipAsync(string text)
    {
        try
        {
            await _reading.WaitAsync(_cts.Token);
            try
            {
                return await _speech.SpeakAsync(text, _cts.Token);
            }
            finally
            {
                _reading.Release();
            }
        }
        catch (Exception ex)
        {
            if (ex is not (OperationCanceledException or ObjectDisposedException))
                _logger.LogWarning(ex, "Room {Room}: the narrator's line could not be read aloud", _room.Code);
            return null;
        }
    }

    /// <summary>The line's clip, if it is ready within <see cref="WittyBitsOptions.NarratorSpeechWaitMs"/>.</summary>
    private async Task<SpeechClip?> SpokenAsync(QuipLine line)
    {
        Task<SpeechClip?> reading = line.Clip ?? ReadQuipAsync(line.Text);
        if (!reading.IsCompleted) await _clock.WaitAsync(TimeSpan.FromMilliseconds(_opt.NarratorSpeechWaitMs), reading);
        return reading.IsCompleted ? await reading : null;
    }

    /// <summary>How long a result stays up: longer with a line to read, and never shorter than the line read aloud.</summary>
    private TimeSpan ResultTime(MatchupResultData result, SpeechClip? spoken)
    {
        TimeSpan show = TimeSpan.FromSeconds(_opt.MatchupResultSeconds + (result.Quip is null ? 0 : _opt.NarratorExtraSeconds)
            + (result.QuipAfterGag ? _opt.NarratorSweepExtraSeconds : 0));
        if (spoken is null) return show;
        TimeSpan needed = TimeSpan.FromMilliseconds((result.QuipAfterGag ? QuipAfterGagStartMs : QuipStartMs) + spoken.DurationMs + AfterQuipMs);
        return needed > show ? needed : show;
    }
}
