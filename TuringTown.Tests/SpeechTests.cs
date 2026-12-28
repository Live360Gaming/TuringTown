using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TuringTown.Services.Speech;

namespace TuringTown.Tests;

public class SpeechTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return answer(request);
        }
    }

    private static (KokoroSpeech Speech, SpeechClips Clips, Handler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        IOptions<SpeechOptions> options = Options.Create(new SpeechOptions { Provider = SpeechProvider.Kokoro, MaxClips = 10 });
        Handler handler = new(answer);
        SpeechClips clips = new(options);
        return (new KokoroSpeech(new HttpClient(handler), clips, options, NullLogger<KokoroSpeech>.Instance), clips, handler);
    }

    private static HttpResponseMessage Mp3(string? duration)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xFB, 1, 2, 3]) };
        if (duration is not null) response.Headers.Add("X-Duration-Ms", duration);
        return response;
    }

    [Fact]
    public async Task A_clip_from_the_service_is_kept_under_an_id_nobody_can_guess()
    {
        (KokoroSpeech speech, SpeechClips clips, Handler handler) = Make(r =>
        {
            Assert.Equal("http://127.0.0.1:5301/speak", r.RequestUri!.ToString());
            return Mp3("2743");
        });

        SpeechClip? clip = await speech.SpeakAsync("  What is Simba's father called?  ", CancellationToken.None);

        Assert.NotNull(clip);
        Assert.Equal(2743, clip.DurationMs);
        Assert.Matches("^[0-9a-f]{32}$", clip.Id);
        Assert.Equal([0xFF, 0xFB, 1, 2, 3], clips.Get(clip.Id));
        Assert.Contains("\"text\":\"What is Simba\\u0027s father called?\"", handler.Bodies[0]);
    }

    [Fact]
    public async Task A_failing_or_odd_answer_means_no_clip_and_never_an_exception()
    {
        Assert.Null(await Make(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)).Speech.SpeakAsync("Hello there", CancellationToken.None));
        Assert.Null(await Make(_ => Mp3(null)).Speech.SpeakAsync("Hello there", CancellationToken.None));
        Assert.Null(await Make(_ => throw new HttpRequestException("refused")).Speech.SpeakAsync("Hello there", CancellationToken.None));
        Assert.Null(await Make(_ => Mp3("100")).Speech.SpeakAsync(new string('a', KokoroSpeech.MaxTextLength + 1), CancellationToken.None));
    }

    [Fact]
    public void Only_the_newest_clips_are_kept()
    {
        SpeechClips clips = new(Options.Create(new SpeechOptions { MaxClips = 10 }));
        string[] ids = Enumerable.Range(0, 12).Select(i => clips.Add([(byte)i])).ToArray();
        Assert.Null(clips.Get(ids[0]));
        Assert.Null(clips.Get(ids[1]));
        Assert.Equal([11], clips.Get(ids[11]));
    }

    [Fact]
    public void The_service_beside_the_app_is_off_by_default_and_gets_none_of_the_apps_settings()
    {
        Assert.False(new SpeechOptions().StartService);

        System.Diagnostics.ProcessStartInfo info = SpeechServiceHost.StartInfo(new SpeechOptions { Endpoint = "http://127.0.0.1:5310/", ServiceDirectory = "/speech" });
        Assert.Equal(("node", "/speech"), (info.FileName, info.WorkingDirectory));
        Assert.Equal(("127.0.0.1", "5310"), (info.Environment["HOST"], info.Environment["PORT"]));
        // The tests' own settings are environment variables too, as the live site's keys are.
        Assert.NotNull(Environment.GetEnvironmentVariable("Ai__Provider"));
        Assert.Empty(info.Environment.Keys.Except(["PATH", "HOME", "TMPDIR", "FFMPEG_BIN", "HOST", "PORT", "NODE_ENV"]));
    }
}
