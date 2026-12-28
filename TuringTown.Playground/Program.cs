using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;
using TuringTown.Services.Storage;

namespace TuringTown.Playground;

/// <summary>
/// Turing Town's rounds outside the game. You write and speak for the humans; the bots write their cards, and after every
/// line you send each bot gets one turn (and may stay quiet), just as in a Lineup. Commands start with "/" (see
/// <see cref="Help"/>). Input comes from the keyboard, a pipe or <c>--script</c>, so a person and an agent can both drive it.
/// </summary>
internal static class PlaygroundApp
{
    internal const string Help = """
        Type a line to say it as the current human. Commands:
          /as <alias|number>   speak as another human
          /answer <text>       the current human's card for this round (before /deal; the rest get a built-in answer)
          /deal                the bots write their cards, and all cards are shown
          /reveal              turn the cards over and start the next round
          /round [prompt]      start a new round without a reveal, on a prompt of your own or a built-in one
          /cards               this round's cards again
          /bots [n]            let every bot take n turns without anyone speaking (default 1)
          {bot1} {human2}...   in any line, replaced by that player's alias; {card1} is bot 1's card number (for scripts)
          /players             who is in the game (roles hidden)   /who   reveal the roles
          /prompt              the last prompt sent to the model    /raw   toggle raw model replies
          /help                this help                            /quit  leave
        Lines starting with # are comments (for scripts).
        """;

    private static async Task<int> Main(string[] args)
    {
        Options opt;
        try
        {
            opt = Options.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }
        if (opt.ShowUsage)
        {
            Console.WriteLine(Options.Usage);
            return 0;
        }

        Agents agents;
        try
        {
            agents = Agents.Build(opt);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not set up the {opt.Provider} bots: {ex.Message}");
            return 1;
        }

        Out.Note($"Bots: {agents.Description}. Tone: {(opt.Policy.FamilyFriendly ? "family" : "mature")}.");

        if (opt.Openers > 0)
        {
            await OpenersAsync(opt, agents);
            return 0;
        }
        if (opt.Cards > 0)
        {
            await BlindTestAsync(opt, agents);
            return 0;
        }

        Session session = new(opt, agents);
        session.PrintPlayers();
        session.StartRound(null);
        Out.Note("Type /help for commands.");

        TextReader input = opt.Script is null ? Console.In : new StreamReader(opt.Script);
        bool echo = opt.Script is not null || Console.IsInputRedirected;
        while (true)
        {
            if (!echo) Console.Write($"{session.Speaker}> ");
            string? line = await input.ReadLineAsync();
            if (line is null) break;
            line = session.Expand(line.Trim());
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (echo && line.StartsWith('/')) Out.Note(line);
            else if (echo) Out.Human(session.Speaker, line);
            if (!await session.HandleAsync(line)) break;
        }

        agents.PrintUsage();
        return 0;
    }

    /// <summary>
    /// Many fresh games, and each bot's first line of a chat nobody has opened. Shows at a glance whether openers repeat.
    /// </summary>
    private static async Task OpenersAsync(Options opt, Agents agents)
    {
        List<string> lines = [];
        for (int game = 1; game <= opt.Openers; game++)
        {
            Session session = new(opt, agents);
            session.StartRound(null, print: false);
            await session.DealAsync(print: false);
            foreach (string? line in await session.OpeningLinesAsync())
            {
                Console.WriteLine($"game {game,2}: {line ?? "(quiet)"}");
                if (line is not null) lines.Add(line);
            }
        }

        int distinct = lines.Select(l => new string(l.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray())).Distinct().Count();
        Out.Note($"{lines.Count} opening lines, {distinct} different.");
        agents.PrintUsage();
    }

    /// <summary>
    /// The blind test: round after round of cards with no chat, and you say which ones the AI wrote. As in the game that is
    /// one or two of them, unless --bots says how many. Ends with how many of your picks were right, next to what guessing would score. Each round is a fresh game, so nothing carries over.
    /// </summary>
    private static async Task BlindTestAsync(Options opt, Agents agents)
    {
        int right = 0, guesses = 0;
        double chance = 0;
        for (int round = 1; round <= opt.Cards; round++)
        {
            int bots = opt.Bots ?? Random.Shared.Next(1, 3);
            Session session = new(opt with { Bots = bots }, agents);
            session.StartRound(null, print: false);
            Out.Note($"--- {round} of {opt.Cards} ---");
            foreach (string human in session.Humans)
            {
                if (!opt.Write) break;
                Console.Write($"{session.Prompt}\n{human}, your answer (Enter for a built-in one)> ");
                if (Console.ReadLine() is { Length: > 0 } text) session.Answer(human, text);
            }
            await session.DealAsync(print: true);
            Console.Write("Which cards did an AI write? (their numbers, or Enter to skip)> ");
            string? line = Console.ReadLine();
            if (line is null) break;
            bool[] picks = line.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Distinct().Select(session.WasAi).OfType<bool>().ToArray();
            int found = picks.Count(wasAi => wasAi);
            Out.Note($"{(picks.Length == 0 ? "Skipped." : found == picks.Length ? "Right!" : found == 0 ? "Fooled." : $"{found} of {picks.Length} right.")} The AI wrote {session.AiCardIds}.");
            guesses += picks.Length;
            right += found;
            chance += picks.Length * bots / (double)(bots + opt.Humans);
        }

        if (guesses > 0) Out.Note($"{right} of your {guesses} picks were an AI's ({right / (double)guesses:P0}); guessing gets {chance / guesses:P0}.");
        agents.PrintUsage();
    }
}

/// <summary>Command-line options.</summary>
internal sealed record Options(AiProvider Provider, int Humans, int? Bots, ContentPolicy Policy, string? Script, int Openers, int Cards, bool Write, bool ShowPrompts, bool ShowUsage, bool Pace)
{
    public const string Usage = """
        dotnet run --project TuringTown.Playground -- [options]
          --provider scripted|foundry   which bots (default: Ai:Provider from appsettings and user secrets)
          --humans <n>                  how many humans you play (default 3)
          --bots <n>                    how many bots, each with a card (default 1; with --cards 1 or 2 at random)
          --mature                      mature tone (default family friendly)
          --script <file>               read the input from a file instead of the keyboard
          --cards <n>                   a blind test: n rounds of cards, you pick the AI's, then your score against chance
          --write                       with --cards: write the humans' cards yourself (otherwise built-in answers)
          --openers <n>                 play n fresh games and print each bot's first line, then stop
          --show-prompts                print every prompt sent to the model
          --no-pace                     let bots speak on every turn (the game holds a bot to about 1.3x a human's lines)
        """;

    public static Options Parse(string[] args)
    {
        AiProvider? provider = null;
        int humans = 3, openers = 0, cards = 0;
        int? bots = null;
        bool mature = false, prompts = false, usage = false, pace = true, write = false;
        string? script = null;

        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            int Count(int min, int max)
            {
                string flag = args[i];
                return int.TryParse(Next(), out int n) && n >= min && n <= max ? n : throw new ArgumentException($"{flag} must be {min}-{max}.");
            }

            switch (args[i])
            {
                case "--provider":
                    provider = Enum.TryParse(Next(), ignoreCase: true, out AiProvider p) ? p : throw new ArgumentException("--provider is scripted or foundry.");
                    break;
                case "--humans": humans = Count(1, 8); break;
                case "--bots": bots = Count(1, 4); break;
                case "--openers": openers = Count(1, 100); break;
                case "--cards": cards = Count(1, 100); break;
                case "--write": write = true; break;
                case "--mature": mature = true; break;
                case "--show-prompts": prompts = true; break;
                case "--no-pace": pace = false; break;
                case "--script":
                    script = Next();
                    if (!File.Exists(script)) throw new ArgumentException($"There is no script file {script}.");
                    break;
                case "--help" or "-h": usage = true; break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }

        return new Options(provider ?? Config.Load().GetSection("Ai").Get<AiOptions>()?.Provider ?? AiProvider.Scripted,
            humans, bots, new ContentPolicy(!mature), script, openers, cards, write, prompts, usage, pace);
    }
}

/// <summary>The app's own configuration: the repo's appsettings.json, then the app's user secrets, then the environment.</summary>
internal static class Config
{
    public static IConfiguration Load()
    {
        ConfigurationBuilder builder = new();
        string? settings = FindAppSettings();
        if (settings is not null) builder.AddJsonFile(settings, optional: true);
        // The same user secrets as the server (its assembly carries the UserSecretsId).
        builder.AddUserSecrets(typeof(AiOptions).Assembly, optional: true);
        builder.AddEnvironmentVariables();
        return builder.Build();
    }

    private static string? FindAppSettings()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "appsettings.json");
            if (File.Exists(candidate) && File.Exists(Path.Combine(dir.FullName, "TuringTown.csproj"))) return candidate;
        }
        return null;
    }
}

/// <summary>The bot agent and (on the real model) a recorder for the prompts and replies.</summary>
internal sealed class Agents
{
    private Agents(IBotAgent bot, string description, RecordingLlm? llm)
    {
        Bot = bot;
        Description = description;
        Llm = llm;
    }

    public IBotAgent Bot { get; }
    public string Description { get; }
    public RecordingLlm? Llm { get; }

    public static Agents Build(Options opt)
    {
        if (opt.Provider != AiProvider.Foundry) return new Agents(new ScriptedBotAgent(), "scripted (offline)", null);

        IConfiguration config = Config.Load();
        AiOptions ai = config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
        ai.Provider = AiProvider.Foundry;
        FoundryOptions foundry = config.GetSection("Foundry").Get<FoundryOptions>() ?? new FoundryOptions();

        ValidateOptionsResult check = new AiOptionsValidator(Microsoft.Extensions.Options.Options.Create(foundry)).Validate(null, ai);
        if (check.Failed) throw new InvalidOperationException(string.Join(" ", check.Failures!));

        IOptions<AiOptions> aiOptions = Microsoft.Extensions.Options.Options.Create(ai);
        RecordingLlm llm = new(new FoundryLlmClient(Microsoft.Extensions.Options.Options.Create(foundry), aiOptions), opt.ShowPrompts);
        GuardedLlmClient guarded = new(llm, new AiBudget(aiOptions, TimeProvider.System), NullLogger<GuardedLlmClient>.Instance);

        // No fallback on purpose: the playground shows a failure instead of hiding it.
        FoundryBotAgent bot = new(guarded, new BotPrompts(), aiOptions, NullLogger<FoundryBotAgent>.Instance);
        return new Agents(bot, $"Foundry, chat effort {ai.Calls.Get(TuringTownAiCalls.Chat).ReasoningEffort}, card effort {ai.Calls.Get(TuringTownAiCalls.Answer).ReasoningEffort}", llm);
    }

    private readonly GuardTally _guard = new();

    public void PrintUsage()
    {
        if (Llm is null) return;
        Out.Note($"Model calls: {Llm.Calls}, tokens in {Llm.InputTokens} (cached {Llm.CachedTokens}), out {Llm.OutputTokens} (reasoning {Llm.ReasoningTokens}).");
        foreach (string line in Llm.LatencyLines()) Out.Note(line);
        Out.Note($"Guard rejects: {_guard.Summary()}");
    }
}

/// <summary>Remembers the last prompt and reply, and counts tokens.</summary>
internal sealed class RecordingLlm(ILlmClient inner, bool showPrompts) : ILlmClient
{
    public LlmCall? LastCall { get; private set; }
    public string? LastReply { get; private set; }
    public bool ShowRaw { get; set; }
    public int Calls, InputTokens, CachedTokens, OutputTokens, ReasoningTokens;
    private readonly List<(string Kind, double Seconds, string? Failure)> _timings = [];

    public async Task<LlmResult> CompleteAsync(LlmCall call, CancellationToken ct)
    {
        LastCall = call;
        if (showPrompts) Out.Prompt(call.Kind, call.User);
        Stopwatch watch = Stopwatch.StartNew();
        LlmResult result;
        try
        {
            result = await inner.CompleteAsync(call, ct);
        }
        catch (Exception ex)
        {
            lock (_timings) _timings.Add((call.Kind, watch.Elapsed.TotalSeconds, ex.GetType().Name));
            throw;
        }
        lock (_timings) _timings.Add((call.Kind, watch.Elapsed.TotalSeconds, null));
        LastReply = result.Text;
        Interlocked.Increment(ref Calls);
        Interlocked.Add(ref InputTokens, result.InputTokens);
        Interlocked.Add(ref CachedTokens, result.CachedTokens);
        Interlocked.Add(ref OutputTokens, result.OutputTokens);
        Interlocked.Add(ref ReasoningTokens, result.ReasoningTokens);
        if (ShowRaw) Out.Note($"raw {call.Kind}: {result.Text}");
        return result;
    }

    /// <summary>Per kind of call: how many, median, p90 and max seconds, and the failures by type.</summary>
    public IEnumerable<string> LatencyLines()
    {
        (string Kind, double Seconds, string? Failure)[] all;
        lock (_timings) all = _timings.ToArray();
        foreach (IGrouping<string, (string Kind, double Seconds, string? Failure)> kind in all.GroupBy(t => t.Kind).OrderBy(g => g.Key))
        {
            double[] s = kind.Select(t => t.Seconds).Order().ToArray();
            string failures = string.Join(", ", kind.Where(t => t.Failure is not null).GroupBy(t => t.Failure).Select(g => $"{g.Key} x{g.Count()}"));
            yield return $"Latency {kind.Key}: {s.Length} calls, median {s[s.Length / 2]:0.0}s, p90 {s[Math.Min(s.Length - 1, (int)(s.Length * 0.9))]:0.0}s, max {s[^1]:0.0}s"
                + (failures.Length > 0 ? $", failed: {failures}" : "");
        }
    }
}

/// <summary>Counts the guard's rejections by reason, from the AI code's own metrics (the same counters production reports).</summary>
internal sealed class GuardTally : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, long> _counts = [];

    public GuardTally()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == AiMetrics.MeterName && instrument.Name == "ai.guard_rejects") listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string reason = "";
            foreach (KeyValuePair<string, object?> tag in tags)
                if (tag.Key == "reason") reason = tag.Value?.ToString() ?? "";
            lock (_counts) _counts[reason] = _counts.GetValueOrDefault(reason) + value;
        });
        _listener.Start();
    }

    public string Summary()
    {
        lock (_counts)
            return _counts.Count == 0 ? "none" : string.Join(", ", _counts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} x{kv.Value}"));
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>One Turing Town game: the seats, the rounds of cards, and the chat.</summary>
internal sealed class Session
{
    private sealed record Seat(Guid Id, string Alias, bool IsBot);

    private sealed record Card(string Id, Seat Author, string Text);

    // The engine's defaults, so a bot here sees what a bot in a real game sees.
    private static readonly TuringTownOptions Defaults = new();

    private readonly Options _opt;
    private readonly Agents _agents;
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly List<Seat> _seats = [];
    private readonly List<ChatLine> _chat = [];
    private readonly List<RoundOutcome> _history = [];
    private readonly List<string> _humanTexts = [];
    private readonly Dictionary<Guid, string> _answers = [];
    private readonly Dictionary<Guid, List<OwnAnswer>> _ownAnswers = [];
    private readonly Dictionary<Guid, List<string>> _ownLines = [];
    private readonly Dictionary<Guid, List<ChatLine>> _mentions = [];
    // Moods as the engine moves them: here only an accusation that @mentions a bot.
    private readonly BotMoods _moods = new(() => DateTimeOffset.UtcNow);
    private readonly Queue<string> _prompts;
    private Card[] _cards = [];
    private int _round;
    private readonly Dictionary<Guid, int> _postedThisRound = [];
    private int _humanLinesThisRound;
    // The bots in the order they join the round's chat (TuringTownEngine.PacedBudget).
    private Guid[] _paceOrder = [];

    public Session(Options opt, Agents agents)
    {
        _opt = opt;
        _agents = agents;
        _prompts = new Queue<string>(TownPrompts.Shuffled(opt.Policy));
        // Bots and humans in a random order, as in the game, so a seat number gives nothing away.
        foreach (bool isBot in Enumerable.Repeat(false, opt.Humans).Concat(Enumerable.Repeat(true, opt.Bots ?? 1)).OrderBy(_ => Random.Shared.Next()))
            _seats.Add(new Seat(Guid.NewGuid(), Aliases.PickRandom(_seats.Select(x => x.Alias)).Name, isBot));
        Speaker = _seats.First(x => !x.IsBot).Alias;
    }

    public string Speaker { get; private set; }
    public string Prompt { get; private set; } = "";
    public IEnumerable<string> Humans => _seats.Where(s => !s.IsBot).Select(s => s.Alias);
    public string AiCardIds => string.Join(" and ", _cards.Where(c => c.Author.IsBot).Select(c => $"number {c.Id}"));

    private Seat[] Bots => _seats.Where(s => s.IsBot).ToArray();

    /// <summary>Whether an AI wrote the card with this number, or null when there is no such card.</summary>
    public bool? WasAi(string cardId) => _cards.FirstOrDefault(c => c.Id == cardId)?.Author.IsBot;

    public void Answer(string alias, string text) => _answers[_seats.First(s => s.Alias == alias).Id] = text;

    // ---------------------------------------------------------------- rounds

    public void StartRound(string? prompt, bool print = true)
    {
        if (_prompts.Count == 0)
            foreach (string p in TownPrompts.Shuffled(_opt.Policy)) _prompts.Enqueue(p);
        Prompt = string.IsNullOrWhiteSpace(prompt) ? _prompts.Dequeue() : prompt;
        _round++;
        _answers.Clear();
        _cards = [];
        // As in the engine: a bot is shown this round's chat only, and an old accusation is forgotten.
        _chat.Clear();
        _mentions.Clear();
        _moods.Forget(MoodEvent.Accused);
        _paceOrder = Bots.OrderBy(_ => Random.Shared.Next()).Select(b => b.Id).ToArray();
        _postedThisRound.Clear();
        _humanLinesThisRound = 0;
        if (print) Out.Note($"--- round {_round}: {Prompt}\n/answer <text> writes {Speaker}'s card, /deal shows them all.");
    }

    /// <summary>
    /// The humans' missing cards are filled in, then the bots write theirs one after another as in the game: each sees what
    /// some of the humans (at least half) and the bots before it wrote, takes the form of one human answer, and gets a second try.
    /// </summary>
    public async Task DealAsync(bool print)
    {
        foreach (Seat human in _seats.Where(s => !s.IsBot && !_answers.ContainsKey(s.Id)))
            _answers[human.Id] = TownPrompts.ScriptedAnswer(Prompt, _answers.Values.ToArray(), human.Id);
        string[] room = _answers.Values.ToArray();
        _humanTexts.AddRange(room);

        string[] shown = _ownAnswers.Values.SelectMany(a => a).Select(a => a.Text).ToArray();
        string[] forms = room.OrderBy(_ => Random.Shared.Next()).ToArray();
        List<string> botCards = [];
        foreach (Seat bot in Bots)
        {
            string form = forms[botCards.Count % forms.Length];
            string[] rest = room.Except([form]).OrderBy(_ => Random.Shared.Next()).ToArray();
            string[] seen = [form, .. rest.Take(Random.Shared.Next(rest.Length / 2, rest.Length + 1)), .. botCards];
            List<string> refused = [];
            string? card = null;
            for (int attempt = 0; attempt < 2 && card is null; attempt++)
            {
                try
                {
                    card = await _agents.Bot.WriteAnswerAsync(new AnswerRequest(_opt.Policy, Prompt, seen, Defaults.AnswerMaxLength, Context(bot))
                    {
                        WriteLike = form,
                        Refused = refused.ToArray()
                    }, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Out.Error($"A bot's card failed: {ex.Message}");
                    continue;
                }

                if (card is null) Out.Error("A bot had no usable card.");
                else if (ChatFilter.Check(PromptText.NormalizeDashes(card), Defaults.AnswerMaxLength, out string clean) != ChatCheck.Ok || NearCopy.IsNearCopy(clean, _answers.Values))
                {
                    Out.Error($"A bot's card was refused (a near copy, too long or filtered): {card}");
                    refused.Add(card);
                    card = null;
                }
                else card = clean;
            }
            if (card is null) Out.Error("Both tries failed: a built-in card, as in a game.");
            card ??= TownPrompts.ScriptedAnswer(Prompt, _answers.Values.ToArray(), bot.Id, shown: shown);
            card = Typed(card, bot, Defaults.BotCardTypoPercent, Defaults.AnswerMaxLength);
            botCards.Add(card);
            _answers[bot.Id] = card;
            OwnedBy(_ownAnswers, bot).Add(new OwnAnswer(Prompt, _answers[bot.Id]));
        }

        _cards = _seats.OrderBy(_ => Random.Shared.Next()).Select((s, i) => new Card((i + 1).ToString(), s, _answers[s.Id])).ToArray();
        if (print) PrintCards();
    }

    /// <summary>Now and then a typing slip, as the game puts in.</summary>
    private string Typed(string text, Seat bot, int percent, int maxLength) =>
        BotTyping.Type(text, new BotKey(_gameId, bot.Id), StyleProfile.From(_humanTexts), percent, maxLength, CryptoRandomSource.Instance,
            _seats.Select(s => s.Alias).ToArray());

    private void PrintCards()
    {
        Console.WriteLine(Prompt);
        foreach (Card card in _cards) Console.WriteLine($"  {card.Id}. {card.Text}");
    }

    /// <summary>Turns the cards over as the Reveal does (nobody's picks are counted here) and starts the next round.</summary>
    private void Reveal()
    {
        foreach (Card card in _cards) Out.Note($"  {card.Id}. {card.Text}  <- {(card.Author.IsBot ? "AI" : "human")} ({card.Author.Alias})");
        _history.Add(new RoundOutcome(_round, Prompt, _cards.Select(c => new RevealedCard(c.Id, c.Text, 0, c.Author.IsBot)).ToArray()));
        StartRound(null);
    }

    private BotContext Context(Seat bot) =>
        new(new BotKey(_gameId, bot.Id), bot.Alias, _round,
            _seats.Where(s => s.Id != bot.Id).Select(s => s.Alias).ToArray(),
            _history.ToArray(),
            OwnedBy(_ownAnswers, bot).ToArray(),
            OwnedBy(_ownLines, bot).TakeLast(Defaults.BotOwnLinesContext).Select(t => new ChatLine(bot.Alias, t)).ToArray(),
            StyleProfile.From(_humanTexts),
            Defaults.ChatMaxLength);

    private static List<T> OwnedBy<T>(Dictionary<Guid, List<T>> all, Seat bot)
    {
        if (!all.TryGetValue(bot.Id, out List<T>? mine)) all[bot.Id] = mine = [];
        return mine;
    }

    // ---------------------------------------------------------------- input

    /// <summary>
    /// Replaces {bot1}, {human1} and so on with those players' aliases (in seat order), and {card1} with the number of bot 1's
    /// card, so a script can speak to and about a bot without knowing what was drawn. Only the typed line sees them, never a bot.
    /// </summary>
    public string Expand(string line)
    {
        if (!line.Contains('{')) return line;
        Seat[] bots = Bots, humans = _seats.Where(s => !s.IsBot).ToArray();
        for (int i = 0; i < bots.Length; i++)
        {
            line = line.Replace($"{{bot{i + 1}}}", bots[i].Alias);
            line = line.Replace($"{{card{i + 1}}}", _cards.FirstOrDefault(c => c.Author == bots[i])?.Id ?? "?");
        }
        for (int i = 0; i < humans.Length; i++) line = line.Replace($"{{human{i + 1}}}", humans[i].Alias);
        return line;
    }

    /// <summary>Handles one line of input. False means quit.</summary>
    public async Task<bool> HandleAsync(string line)
    {
        if (!line.StartsWith('/'))
        {
            if (!Dealt()) return true;
            Say(Speaker, line, bot: false);
            await BotsRespondAsync();
            return true;
        }

        string[] parts = line.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string arg = parts.Length > 1 ? parts[1] : "";
        switch (parts[0].ToLowerInvariant())
        {
            case "/quit" or "/exit": return false;
            case "/help": Console.WriteLine(PlaygroundApp.Help); break;
            case "/as": SwitchSpeaker(arg); break;
            case "/answer":
                if (_cards.Length > 0) Out.Error("The cards are dealt. /reveal or /round starts the next round.");
                else if (arg.Length == 0 || arg.Length > Defaults.AnswerMaxLength) Out.Error($"Usage: /answer <up to {Defaults.AnswerMaxLength} characters>");
                else Answer(Speaker, arg);
                break;
            case "/deal":
                if (_cards.Length == 0) await DealAsync(print: true);
                else PrintCards();
                break;
            case "/cards":
                if (Dealt()) PrintCards();
                break;
            case "/reveal":
                if (Dealt()) Reveal();
                break;
            case "/round": StartRound(arg); break;
            case "/bots":
                if (!Dealt()) break;
                int turns = int.TryParse(arg, out int n) && n > 0 ? Math.Min(n, 20) : 1;
                for (int i = 0; i < turns; i++) await BotsRespondAsync();
                break;
            case "/players": PrintPlayers(); break;
            case "/who":
                foreach (Seat s in _seats) Out.Note($"{s.Alias}: {(s.IsBot ? "BOT" : "human")}{(_cards.FirstOrDefault(c => c.Author == s) is { } c ? $", card {c.Id}" : "")}");
                break;
            case "/prompt":
                if (_agents.Llm?.LastCall is { } call)
                {
                    Out.Prompt(call.Kind + " (system)", call.System);
                    Out.Prompt(call.Kind + " (user)", call.User);
                    Out.Note($"reply: {_agents.Llm.LastReply}");
                }
                else Out.Note("No model call yet (the scripted bots make none).");
                break;
            case "/raw":
                if (_agents.Llm is null) Out.Note("The scripted bots make no model calls.");
                else Out.Note($"Raw replies {((_agents.Llm.ShowRaw = !_agents.Llm.ShowRaw) ? "on" : "off")}.");
                break;
            default: Out.Error($"Unknown command {parts[0]}. Type /help."); break;
        }
        return true;
    }

    private bool Dealt()
    {
        if (_cards.Length == 0) Out.Error("No cards yet: /deal first.");
        return _cards.Length > 0;
    }

    private void SwitchSpeaker(string arg)
    {
        Seat[] humans = _seats.Where(s => !s.IsBot).ToArray();
        Seat? pick = int.TryParse(arg, out int n) && n >= 1 && n <= humans.Length
            ? humans[n - 1]
            : humans.FirstOrDefault(h => h.Alias.Equals(arg, StringComparison.OrdinalIgnoreCase));
        if (pick is null) Out.Error("Usage: /as <alias or number of a human you play>");
        else Speaker = pick.Alias;
    }

    // ---------------------------------------------------------------- the chat

    private void Say(string alias, string text, bool bot)
    {
        ChatLine line = new(alias, text);
        _chat.Add(line);
        // Queue the line for every bot it @mentions, as the engine does.
        foreach (Seat b in Bots.Where(b => b.Alias != alias && text.Contains("@" + b.Alias, StringComparison.OrdinalIgnoreCase)))
        {
            OwnedBy(_mentions, b).Add(line);
            if (BotMoods.IsAccusation(text)) _moods.Feel(b.Id, MoodEvent.Accused);
        }
        if (bot) Out.Bot(alias, text);
        else _humanLinesThisRound++;
    }

    /// <summary>
    /// How many lines a bot may have said this round, as the engine's PaceBudget with BotPaceToHumans on (the real-AI
    /// default): about 1.3x what a human has said, none while they are silent, at most BotMessagesPerRound.
    /// </summary>
    private int PaceBudget(Seat bot) => _opt.Pace
        ? TuringTownEngine.PacedBudget(_humanLinesThisRound, _seats.Count(s => !s.IsBot), Defaults.BotMessagesPerRound,
            Array.IndexOf(_paceOrder, bot.Id), _paceOrder.Length)
        : int.MaxValue;

    /// <summary>Every bot gets one turn, the ones that were @mentioned first.</summary>
    private async Task BotsRespondAsync()
    {
        foreach (Seat bot in Bots.OrderByDescending(b => OwnedBy(_mentions, b).Count > 0).ThenBy(_ => Random.Shared.Next()).ToArray())
        {
            // As in the engine: a bot that has said its share waits, unless someone @mentioned it.
            if (_postedThisRound.GetValueOrDefault(bot.Id) >= PaceBudget(bot) && OwnedBy(_mentions, bot).Count == 0)
            {
                Out.Note($"{bot.Alias} waits (pacing: it has said its share this round; --no-pace turns this off)");
                continue;
            }
            await BotTurnAsync(bot, print: true);
        }
    }

    public async Task<string?[]> OpeningLinesAsync()
    {
        List<string?> lines = [];
        foreach (Seat bot in Bots) lines.Add(await BotTurnAsync(bot, print: false));
        return lines.ToArray();
    }

    private async Task<string?> BotTurnAsync(Seat bot, bool print)
    {
        ChatLine[] mentions = OwnedBy(_mentions, bot).ToArray();
        _mentions.Remove(bot.Id);
        ChatRequest request = new(_opt.Policy, Prompt, _cards.Select(c => new LineupCard(c.Id, c.Text)).ToArray(),
            _cards.First(c => c.Author == bot).Id, _chat.TakeLast(Defaults.BotContextLines).ToArray(), mentions, Context(bot))
        {
            Mood = _moods.Describe(bot.Id)
        };
        if (request.Mood is { } mood && print) Out.Note($"{bot.Alias}: {mood}");

        Stopwatch watch = Stopwatch.StartNew();
        string? line;
        try
        {
            line = await _agents.Bot.NextChatMessageAsync(request, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Out.Error($"{bot.Alias}'s chat call failed after {watch.Elapsed.TotalSeconds:0.0}s: {ex.Message} (in a game: silence)");
            return null;
        }

        if (line is null)
        {
            if (print) Out.Note($"{bot.Alias} stays quiet ({watch.Elapsed.TotalSeconds:0.0}s)");
            return null;
        }

        line = Typed(PromptText.NormalizeDashes(line.Trim()), bot, Defaults.BotChatTypoPercent, Defaults.ChatMaxLength);
        _moods.Spoke(bot.Id);
        OwnedBy(_ownLines, bot).Add(line);
        _postedThisRound[bot.Id] = _postedThisRound.GetValueOrDefault(bot.Id) + 1;
        if (print)
        {
            Say(bot.Alias, line, bot: true);
            Out.Note($"  ({watch.Elapsed.TotalSeconds:0.0}s)");
        }
        else _chat.Add(new ChatLine(bot.Alias, line));
        return line;
    }

    public void PrintPlayers()
    {
        Out.Note($"Players: {string.Join(", ", _seats.Select(s => s.Alias))}");
        Out.Note($"You play: {string.Join(", ", Humans.Select((h, i) => $"{i + 1}={h}"))}. Speaking as {Speaker}.");
    }
}

/// <summary>Console output with a little colour (ignored when redirected).</summary>
internal static class Out
{
    private static readonly object Gate = new();

    public static void Bot(string alias, string text) => Write(ConsoleColor.Cyan, $"{alias}: {text}");
    public static void Human(string alias, string text) => Write(ConsoleColor.White, $"{alias}: {text}");
    public static void Note(string text) => Write(ConsoleColor.DarkGray, text);
    public static void Error(string text) => Write(ConsoleColor.Red, text);
    public static void Prompt(string title, string text) => Write(ConsoleColor.DarkYellow, $"===== {title}\n{text}\n=====");

    private static void Write(ConsoleColor color, string text)
    {
        lock (Gate)
        {
            ConsoleColor before = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ForegroundColor = before;
        }
    }
}
