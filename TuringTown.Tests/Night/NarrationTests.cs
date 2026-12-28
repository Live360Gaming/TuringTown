using System.Text.Json;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

public class NarrationTests
{
    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TuringTown.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static string AudioRoot() => Path.Combine(RepoRoot(), "game", "public", "audio");

    [Fact]
    public void The_lists_have_the_expected_unique_lines_in_each_category()
    {
        IReadOnlyList<NarrationEntry> entries = NarrationManifest.Entries;

        Assert.Equal(132, entries.Select(e => e.Key).Distinct().Count());
        Assert.Equal(132, entries.Count);
        Assert.Equal([3, 3, 9, 8, 10, 4, 4, 12, 4, 4, 3, 4, 4, 4, 4, 4, 4, 4, 11, 4, 8, 4, 6, 4, 3], new[] { "introduction", "ending", "goodbye", "lobby_join", "lobby_wait", "lobby_ready", "night_start", "game_end", "scoreboard", "nobody_buzzed", "writing_hurry",
            "bot_caught", "bots_escaped", "sweep", "close_matchup", "buzz_right", "buzz_wrong", "highlights", "cue",
            "town_writing", "town_lineup", "witty_writing", "matchup_vote", "pick_categories", "warming_up" }.Select(c => entries.Count(e => e.Category == c)));
        Assert.All(entries, e => Assert.Matches($@"^[a-z-]+/narration/{e.Key}\.mp3$", e.File));
        Assert.All(entries, e => Assert.False(string.IsNullOrWhiteSpace(e.Transcript)));
    }

    [Fact]
    public void Every_line_has_a_real_mp3_file_as_long_as_its_duration_says()
    {
        Assert.All(NarrationManifest.Entries, e =>
        {
            byte[] data = File.ReadAllBytes(Path.Combine(AudioRoot(), e.File));
            bool frameOrTag = data[0] == 0xFF && (data[1] & 0xE0) == 0xE0 || data[0] == 'I' && data[1] == 'D' && data[2] == '3';
            Assert.True(data.Length > 4000 && frameOrTag, e.Key);
            Assert.InRange(e.DurationMs, 500, 30000);
            Assert.True(Math.Abs(Mp3DurationMs(data) - e.DurationMs) <= 60, $"{e.Key}: durationMs {e.DurationMs}, the file lasts {Mp3DurationMs(data)} ms");
        });
    }

    // tools/Narration records the transcript each clip was generated from; a transcript edited without regenerating
    // its clip (or a line with no clip generated) fails here. See tools/Narration/README.md.
    [Fact]
    public void Every_clip_was_generated_from_its_current_transcript()
    {
        using JsonDocument generated = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "tools", "Narration", "generated.json")));
        Assert.All(NarrationManifest.Entries, e =>
        {
            Assert.True(generated.RootElement.TryGetProperty(e.Key, out JsonElement record), $"{e.Key} has never been generated");
            Assert.True(record.GetProperty("transcript").GetString() == e.Transcript, $"{e.Key}'s transcript changed since its clip was generated");
        });
    }

    [Fact]
    public void A_cue_is_over_before_the_players_need_to_act_on_it() =>
        Assert.All(NarrationManifest.Entries.Where(e => e.Category == "cue"), e => Assert.True(e.DurationMs <= 5000, $"{e.Key} lasts {e.DurationMs} ms"));

    [Fact]
    public void Every_other_goodbye_can_be_picked_and_the_last_one_is_not_repeated()
    {
        Assert.Equal(8, NarrationManifest.Goodbyes.Count);
        Assert.DoesNotContain(NarrationManifest.Thanks, NarrationManifest.Goodbyes);

        string last = NarrationManifest.Goodbyes[0];
        HashSet<string> picked = Enumerable.Range(0, 2000).Select(_ => NarrationManifest.PickGoodbye(last)).ToHashSet();

        Assert.Equal(NarrationManifest.Goodbyes.Skip(1).Order(), picked.Order());
    }

    private static readonly int[] BitratesV1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] BitratesV2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] SampleRates = [44100, 48000, 32000];

    /// <summary>
    /// The length of an MPEG Layer III file, from its frames: the same count tools/Narration/src/mp3.js makes when it
    /// writes durationMs. A leading Xing/Info frame carries no audio and is not counted.
    /// </summary>
    private static int Mp3DurationMs(byte[] data)
    {
        int pos = 0;
        if (data[0] == 'I' && data[1] == 'D' && data[2] == '3')
            pos = 10 + (data[6] << 21 | data[7] << 14 | data[8] << 7 | data[9]) + ((data[5] & 0x10) != 0 ? 10 : 0);

        long samples = 0;
        int sampleRate = 0;
        bool first = true;
        while (pos + 4 <= data.Length)
        {
            byte b1 = data[pos + 1], b2 = data[pos + 2];
            if (data[pos] != 0xFF || (b1 & 0xE0) != 0xE0) break;
            int version = b1 >> 3 & 3, layer = b1 >> 1 & 3, bitrateIndex = b2 >> 4, rateIndex = b2 >> 2 & 3;
            if (version == 1 || layer != 1 || bitrateIndex is 0 or 15 || rateIndex == 3) break;
            bool mpeg1 = version == 3;
            int rate = SampleRates[rateIndex] / (mpeg1 ? 1 : version == 2 ? 2 : 4);
            int bitrate = (mpeg1 ? BitratesV1 : BitratesV2)[bitrateIndex] * 1000;
            int length = (mpeg1 ? 144 : 72) * bitrate / rate + (b2 >> 1 & 1);
            string tag = first ? System.Text.Encoding.Latin1.GetString(data, pos, Math.Min(64, data.Length - pos)) : "";
            if (!tag.Contains("Xing") && !tag.Contains("Info")) samples += mpeg1 ? 1152 : 576;
            sampleRate = rate;
            first = false;
            pos += length;
        }
        Assert.True(sampleRate > 0, "no MP3 frames");
        return (int)Math.Round(samples * 1000.0 / sampleRate);
    }
}
