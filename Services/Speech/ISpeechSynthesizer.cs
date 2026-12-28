using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TuringTown.Services.Speech;

/// <summary>A clip read aloud: its id (the TV fetches <c>/api/speech/{id}</c>) and how long it lasts.</summary>
public sealed record SpeechClip(string Id, int DurationMs);

/// <summary>
/// Reads text aloud. Never throws and never stalls a game: a clip that cannot be made in time is null, and the game shows
/// the words with its own reading time instead.
/// </summary>
public interface ISpeechSynthesizer
{
    Task<SpeechClip?> SpeakAsync(string text, CancellationToken ct);
}

/// <summary>Reads nothing (<see cref="SpeechProvider.None"/>, the default).</summary>
public sealed class NoSpeech : ISpeechSynthesizer
{
    public Task<SpeechClip?> SpeakAsync(string text, CancellationToken ct) => Task.FromResult<SpeechClip?>(null);
}

/// <summary>
/// The Kokoro speech service (<c>tools/Narration</c>, <c>npm run serve</c>): the same model, voice and loudness as the
/// recorded lines. It answers <c>POST /speak {text}</c> with an MP3 and its length in the <c>X-Duration-Ms</c> header.
/// The clips are kept in <see cref="SpeechClips"/> for the TV to fetch.
/// </summary>
public sealed class KokoroSpeech(HttpClient http, SpeechClips clips, IOptions<SpeechOptions> options, ILogger<KokoroSpeech> logger) : ISpeechSynthesizer
{
    public const int MaxTextLength = 400;

    private sealed record Request([property: JsonPropertyName("text")] string Text);

    public async Task<SpeechClip?> SpeakAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length is 0 or > MaxTextLength) return null;
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(options.Value.TimeoutMs);
        try
        {
            using HttpResponseMessage response = await http.PostAsJsonAsync(new Uri(new Uri(options.Value.Endpoint), "speak"), new Request(text), limit.Token);
            response.EnsureSuccessStatusCode();
            byte[] mp3 = await response.Content.ReadAsByteArrayAsync(limit.Token);
            if (!response.Headers.TryGetValues("X-Duration-Ms", out IEnumerable<string>? values) || !int.TryParse(values.FirstOrDefault(), out int ms) || ms <= 0 || mp3.Length == 0)
                return null;
            return new SpeechClip(clips.Add(mp3), ms);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // One line, not a stack trace: while the service is starting or down this happens for every line.
            logger.LogWarning("A line could not be read aloud ({Error}); the words are shown instead",
                ex is OperationCanceledException ? $"not ready after {options.Value.TimeoutMs} ms" : ex.Message);
            return null;
        }
    }
}

/// <summary>
/// The clips read aloud, in memory, by an id nobody can guess (it is only sent with the state that shows the words, so a
/// clip cannot give a question away early). The oldest go once there are more than <see cref="SpeechOptions.MaxClips"/>.
/// </summary>
public sealed class SpeechClips(IOptions<SpeechOptions> options)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _clips = [];
    private readonly Queue<string> _order = new();

    public string Add(byte[] mp3)
    {
        string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        lock (_gate)
        {
            _clips[id] = mp3;
            _order.Enqueue(id);
            while (_order.Count > options.Value.MaxClips) _clips.Remove(_order.Dequeue());
        }
        return id;
    }

    public byte[]? Get(string id)
    {
        lock (_gate)
            return _clips.GetValueOrDefault(id);
    }
}
