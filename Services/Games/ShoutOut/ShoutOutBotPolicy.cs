using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// How a bot plays Shout Out. The server decides this, not a model: a model knows nearly every answer and would buzz
/// in at once, which would give it away. So each bot knows only so much (drawn once per game), sometimes guesses,
/// sometimes stays quiet, and buzzes at the room's own pace: the bots together aim to win as many buzzes as
/// their part of the seats, so they get quicker in a quick room and slower when the room takes its time.
/// </summary>
internal sealed class ShoutOutBotPolicy(ShoutOutOptions options, IRandomSource? random = null)
{
    /// <summary>The pace of the first question (a little careful: a game is short), and how far one buzz moves it.</summary>
    internal const double FirstPace = 1.3;
    internal const double PaceStep = 0.8;

    /// <summary>Nobody reacts to the buzzer opening faster than this, so no bot does either.</summary>
    internal const double FastestBuzzSeconds = 0.3;

    private readonly IRandomSource _random = random ?? CryptoRandomSource.Instance;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, double> _knowledge = [];
    private double _pace = FirstPace;

    /// <summary>A plan for one question: whether the bot knows the answer, and when it buzzes (null: it does not).</summary>
    public readonly record struct BuzzPlan(bool Knows, TimeSpan? BuzzAfter);

    public double KnowledgeOf(Guid bot)
    {
        lock (_gate)
        {
            if (!_knowledge.TryGetValue(bot, out double k))
            {
                double min = Math.Min(options.BotKnowledgeMin, options.BotKnowledgeMax);
                double max = Math.Max(options.BotKnowledgeMin, options.BotKnowledgeMax);
                _knowledge[bot] = k = min + _random.NextDouble() * (max - min);
            }
            return k;
        }
    }

    /// <summary>
    /// Someone won the buzz. The bots slow down after one of theirs and speed up after a human's, by as much as it was
    /// off their fair part: <paramref name="botShare"/>, the bots among the seats that could buzz (0 to 1).
    /// </summary>
    /// <remarks>Not the humans' own buzz times: only the quick ones are ever seen, so a slow room would look quick.</remarks>
    public void RecordBuzz(bool byBot, double botShare)
    {
        lock (_gate)
            _pace = Math.Clamp(_pace * Math.Exp(PaceStep * ((byBot ? 1 : 0) - botShare)), 0.7, 3.0);
    }

    /// <summary>What a bot's time to buzz is multiplied by (0.7 to 3).</summary>
    public double Pace()
    {
        lock (_gate) return _pace;
    }

    public BuzzPlan PlanBuzz(Guid bot, TriviaDifficulty difficulty)
    {
        double shift = difficulty switch { TriviaDifficulty.Easy => 0.1, TriviaDifficulty.Hard => -0.15, _ => 0 };
        bool knows = _random.NextDouble() < Math.Clamp(KnowledgeOf(bot) + shift, 0.05, 0.95);
        // Knowing makes a buzz likely and quick; not knowing makes it a rare, slow guess.
        bool buzzes = _random.NextDouble() < (knows ? 0.8 : 0.2);
        if (!buzzes) return new BuzzPlan(knows, null);

        double dice = _random.NextDouble();
        // A guess waits to see whether anyone knows it, and still fits the time a question is open.
        double seconds = knows ? (FastestBuzzSeconds + 1.6 * dice * dice) * Pace() : (1.5 + 3 * dice) * Math.Min(1.5, Pace());
        return new BuzzPlan(knows, TimeSpan.FromSeconds(Math.Max(FastestBuzzSeconds, seconds)));
    }

    /// <summary>How long the bot takes to pick its answer once it has buzzed, always inside <paramref name="limit"/>.</summary>
    public TimeSpan AnswerDelay(TimeSpan limit)
    {
        double max = Math.Max(0.3, Math.Min(3, limit.TotalSeconds - 1));
        return TimeSpan.FromSeconds(Math.Min(max, 0.8 + _random.NextDouble() * (max - 0.8)));
    }

    /// <summary>The answer index the bot picks: the right one when it knows, otherwise a guess (lucky a quarter of the time).</summary>
    public int PickAnswer(bool knows, int correct, int count)
    {
        if (knows || _random.NextDouble() < 0.25) return correct;
        int[] wrong = Enumerable.Range(0, count).Where(i => i != correct).ToArray();
        return wrong[Math.Min(wrong.Length - 1, (int)(_random.NextDouble() * wrong.Length))];
    }
}
