using System.ComponentModel.DataAnnotations;

namespace TuringTown.Services.Speech;

public enum SpeechProvider
{
    /// <summary>Nothing is read aloud: the TV shows the words and the game uses its own reading time.</summary>
    None,

    /// <summary>The Kokoro speech service (<c>tools/Narration</c>, <c>npm run serve</c>), in the announcer's voice.</summary>
    Kokoro
}

/// <summary>
/// Reading text aloud during a game, such as Shout Out's questions, from the optional "Speech" section. Off by default, so
/// tests and CI never need the voice model. See docs/narration.md.
/// </summary>
public sealed class SpeechOptions
{
    public const string SectionName = "Speech";

    public SpeechProvider Provider { get; set; } = SpeechProvider.None;

    /// <summary>The speech service's address (Kokoro).</summary>
    public string Endpoint { get; set; } = "http://127.0.0.1:5301";

    /// <summary>The longest a clip may take to make; a slower one is dropped and the words are only shown.</summary>
    [Range(1000, 60000)]
    public int TimeoutMs { get; set; } = 15000;

    /// <summary>How many clips are kept for the TVs to fetch; the oldest go first.</summary>
    [Range(10, 10000)]
    public int MaxClips { get; set; } = 300;
}
