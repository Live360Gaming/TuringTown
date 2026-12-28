using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Services.Speech;
using TuringTown.Services.Storage;

var builder = WebApplication.CreateBuilder(args);

Console.WriteLine("Test 1");
Console.WriteLine("Test 12");
Console.WriteLine("Test 13");

builder.Services.AddOpenApi();
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddHealthChecks();
// Compression for the static client (the JS bundle is about 1.8 MB, a quarter of that compressed). Only static files use
// it (see below): API and hub replies carry tokens, and compressing secrets next to text a client chose invites BREACH.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "image/svg+xml"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
builder.Services.AddSingleton<TuringTown.Hubs.FailedJoinLog>();
builder.Services.AddSignalR(o => o.AddFilter<TuringTown.Hubs.HubThrottleFilter>())
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.AddOptions<GameOptions>()
    .Bind(builder.Configuration.GetSection(GameOptions.SectionName))
    .ValidateDataAnnotations()
    // A full room (humans plus the bots the night seats) must not have more seats than there are faces, so repeats stay rare.
    .Validate<GameCatalog>((o, games) => games.SeatsFor(o.MaxPlayers) <= Characters.All.Length,
        $"Game:MaxPlayers is too high for the character art: a full room must not have more seats than there are faces ({Characters.All.Length}). Add human sprites (Models/Characters.cs, constants.js) first.")
    .ValidateOnStart();

builder.Services.AddSingleton<RoomManager>();
builder.Services.AddSingleton<RoomCloser>();
builder.Services.AddHostedService<RoomSweeper>();

// The clock every game runs on (tests swap in a fake one).
builder.Services.AddSingleton(TimeProvider.System);

// Which seasonal art the clients show (Christmas in December, or forced by Season:Mode).
builder.Services.Configure<SeasonOptions>(builder.Configuration.GetSection(SeasonOptions.SectionName));
builder.Services.AddSingleton<SeasonProvider>();
builder.Services.AddOptions<GameNightOptions>().Bind(builder.Configuration.GetSection(GameNightOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<GameNightOptions>>(new NonNegativeOptionsValidator<GameNightOptions>(GameNightOptions.SectionName));

// The games a night can play. Each is one module (Services/Games/<Game>Module.cs) with its own options section, so the
// night and the coordinator never name a game. Its title, planner blurb and "enabled" flag are in game/src/minigames/<id>/data/game.json.
builder.Services.AddGames(builder.Configuration, games => games
    .Add<TuringTownModule, TuringTownOptions>(TuringTownOptions.SectionName)
    .Add<WittyBitsModule, WittyBitsOptions>(WittyBitsOptions.SectionName)
    .Add<CloseCallModule, CloseCallOptions>(CloseCallOptions.SectionName)
    .Add<ShoutOutModule, ShoutOutOptions>(ShoutOutOptions.SectionName));

// The AI. The tunables are in the "Ai" section of appsettings.json. Where the model lives (Endpoint, Deployment, ApiKey) is the
// "Foundry" section: user secrets in Development, the same keys as environment variables (Foundry__Endpoint) in production.
// Ai:Provider is Scripted by default, so everything runs offline with no keys.
// Each game declares the kinds of model call it makes (Ai:Calls:<Kind>) in its own registration, with their defaults.
builder.Services.AddAiOptions(builder.Configuration.GetSection(AiOptions.SectionName)).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AiOptions>, AiOptionsValidator>();
builder.Services.AddOptions<FoundryOptions>().Bind(builder.Configuration.GetSection(FoundryOptions.SectionName));
builder.Services.AddOptions<StorageOptions>().Bind(builder.Configuration.GetSection(StorageOptions.SectionName))
    .Validate(o => !o.ArchiveTranscripts || o.Provider != StorageProvider.LocalFile || builder.Environment.IsDevelopment(),
        "Storage:Provider=LocalFile is only available in Development.")
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<StorageOptions>, StorageOptionsValidator>();
builder.Services.AddOptions<ContentSafetyOptions>().Bind(builder.Configuration.GetSection(ContentSafetyOptions.SectionName))
    .Validate(o => o.Provider != ContentSafetyProvider.Azure || Uri.TryCreate(o.Endpoint, UriKind.Absolute, out _),
        "ContentSafety:Endpoint is missing or is not an absolute URL.")
    .ValidateOnStart();

// Reading text aloud during a game (Shout Out's questions, Witty Bits' narrator): off by default, the Kokoro speech service when set up.
builder.Services.AddOptions<SpeechOptions>().Bind(builder.Configuration.GetSection(SpeechOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(o => o.Provider != SpeechProvider.Kokoro || Uri.TryCreate(o.Endpoint, UriKind.Absolute, out _),
        "Speech:Endpoint is missing or is not an absolute URL.")
    .ValidateOnStart();
builder.Services.AddSingleton<SpeechClips>();
builder.Services.AddHttpClient<KokoroSpeech>();
builder.Services.AddSingleton<ISpeechSynthesizer>(sp =>
    sp.GetRequiredService<IOptions<SpeechOptions>>().Value.Provider == SpeechProvider.Kokoro
        ? sp.GetRequiredService<KokoroSpeech>()
        : new NoSpeech());
// The image with the voice in it runs the service itself (Speech:StartService); it does nothing otherwise.
builder.Services.AddHostedService<SpeechServiceHost>();

builder.Services.AddSingleton<BotPrompts>();
builder.Services.AddSingleton<AiBudget>();

// Each night runs on the real AI while the budget allows and on the scripted agents otherwise (a failed call also falls
// back). Each game registers its own agents (IGameModule.AddServices); they all share this one model client, made the
// first time a night uses the real AI.
builder.Services.AddSingleton<NightAiSelector>();
builder.Services.AddSingleton<ILlmClient>(sp => new GuardedLlmClient(
    new FoundryLlmClient(sp.GetRequiredService<IOptions<FoundryOptions>>(), sp.GetRequiredService<IOptions<AiOptions>>()),
    sp.GetRequiredService<AiBudget>(), sp.GetRequiredService<ILogger<GuardedLlmClient>>()));

// Content safety for every chat line, answer and generated question (Azure AI Content Safety when configured).
builder.Services.AddSingleton<IContentFilter>(sp =>
{
    IOptions<ContentSafetyOptions> options = sp.GetRequiredService<IOptions<ContentSafetyOptions>>();
    return options.Value.Provider == ContentSafetyProvider.Azure
        ? new SeverityContentFilter(new AzureContentSafetyClient(options), options, sp.GetRequiredService<ILogger<SeverityContentFilter>>())
        : new AllowAllContentFilter();
});

// The AI team's coach, which picks the order of the night's games (a random order offline). The night's own timeout
// (GameNight:PlanningMaxSeconds) and its random-order fallback cover the real planner.
builder.Services.AddSingleton<IGameNightPlanner, ScriptedGameNightPlanner>();
builder.Services.AddAiAgent<IGameNightPlanner>(sp => sp.GetRequiredService<IGameNightPlanner>(),
    (ai, _) => new FoundryGameNightPlanner(ai.Llm, ai.Prompts, ai.Options));
builder.Services.AddSingleton<IRoomBroadcaster, SignalRRoomBroadcaster>();
builder.Services.AddSingleton<GameCoordinator>();
builder.Services.AddSingleton<GameActionRouter>();

// Creating and joining rooms is limited per client address, so a script cannot spin up rooms (and AI games) without end.
// Behind Azure's front end the client address is in X-Forwarded-For; only the last entry (added by that front end) is used.
builder.Services.AddOptions<RateLimitOptions>().Bind(builder.Configuration.GetSection(RateLimitOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(Program.RoomRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = http.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value.RoomRequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

// Say which AI is running and how it signs in (never a value), so a wrong environment or a missing key is obvious in the log.
{
    AiOptions ai = app.Services.GetRequiredService<IOptions<AiOptions>>().Value;
    bool hasKey = !string.IsNullOrWhiteSpace(app.Services.GetRequiredService<IOptions<FoundryOptions>>().Value.ApiKey);
    app.Logger.LogInformation("AI: {Provider}{Auth}. Environment: {Environment}.",
        ai.Provider,
        ai.Provider != AiProvider.Foundry ? " (offline scripted bots and built-in content)"
            : hasKey ? ", signing in with the API key"
            : ", signing in with Entra ID (DefaultAzureCredential): no Foundry:ApiKey was found, so your identity or the app's managed identity needs the Cognitive Services OpenAI User role",
        app.Environment.EnvironmentName);
}

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// This middleware ensures that ONLY GET method requests can be cached by the browser.
// This absolutely 100% prevents any other http methods from being stored and recycled from a browser cache.
// I'm not sure if this is necessary, but I think it's a good catch-all to prevent us scratching our heads
// in frustration down the line.
app.Use(async (context, next) =>
{
    if (context.Request.Method != "GET")
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
            context.Response.Headers.Pragma = "no-cache";
            context.Response.Headers.Expires = "0";
            return Task.CompletedTask;
        });
    }

    await next();
});

app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.StartsWithSegments("/hubs"),
    branch => branch.UseResponseCompression());
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = Program.StaticCacheControl(context.Context.Request.Path)
});

app.UseRouting();
app.UseRateLimiter();

app.MapControllers();
app.MapHub<TuringTown.Hubs.GameHub>("/hubs/game");

// Liveness check used by the CI/deploy smoke tests. Available in all environments.
app.MapHealthChecks("/api/test");

app.Run();

// Lets the integration tests start the whole app (WebApplicationFactory<Program>).
public partial class Program
{
    /// <summary>The rate limit policy for creating and joining rooms.</summary>
    public const string RoomRateLimit = "rooms";

    // Vite's bundle: assets/<name>-<8-character hash>.js or .css. The public art also lives in assets/, but never with a hash.
    private static readonly Regex HashedBundle = new(@"^/assets/[^/]+-[A-Za-z0-9_-]{8}\.(js|css)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The Cache-Control of a static file. The page names the current build's hashed files, so a browser must check it every
    /// time (otherwise a rebuilt server can be driving yesterday's client); the hashed bundle never changes under its name,
    /// so it is kept for a year. Unhashed stylesheets and data (style.css, version.json, a season's manifest.json) must match
    /// the build too, so they are checked every time like the page. The art, audio and fonts keep their names when they
    /// change, so they are kept for an hour.
    /// </summary>
    public static string StaticCacheControl(string? path) =>
        path is null || path == "/" || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? "no-cache"
        : HashedBundle.IsMatch(path) ? "public, max-age=31536000, immutable"
        : path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "no-cache"
        : "public, max-age=3600";
}
