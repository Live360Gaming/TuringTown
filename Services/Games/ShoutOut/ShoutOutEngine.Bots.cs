using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Speech;

namespace TuringTown.Services.Games;

// The bots: how they vote for categories, buzz and answer is decided here (ShoutOutBotPolicy), never by a model.
public sealed partial class ShoutOutEngine
{
    private async Task BotCategoryVoteAsync(Guid bot, IReadOnlyList<TriviaCategory> offered, TimeSpan stageLength, CancellationToken ct)
    {
        try
        {
            int maxMs = (int)Math.Max(0, Math.Min(_opt.BotCategoryMaxDelayMs, stageLength.TotalMilliseconds - 2000));
            await _clock.Delay(GameClock.RandomDelay(Math.Min(_opt.BotCategoryMinDelayMs, maxMs), maxMs, _random), ct);
            int picks = 1 + _random.Next(Math.Max(1, _opt.MaxCategoryPicks));
            string[] ids = _random.Shuffled(offered).Take(picks).Select(c => c.Id).ToArray();
            lock (_gate)
            {
                if (_room.State.Stage != ShoutOutStages.Categories) return;
                _categoryVotes[bot] = ids;
            }
            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The vote is over.
        }
    }

    private async Task BotBuzzAsync(Guid bot, TriviaQuestion question, DateTimeOffset opensAt,
        Dictionary<Guid, ShoutOutBotPolicy.BuzzPlan> plans, CancellationToken ct)
    {
        try
        {
            ShoutOutBotPolicy.BuzzPlan plan = _bots.PlanBuzz(bot, question.Difficulty);
            lock (plans) plans[bot] = plan;
            if (plan.BuzzAfter is not { } after) return;

            TimeSpan wait = opensAt - _clock.UtcNow + after;
            if (wait > TimeSpan.Zero) await _clock.Delay(wait, ct);
            TryBuzz(bot, out _);
        }
        catch (OperationCanceledException)
        {
            // Someone else buzzed, or time ran out.
        }
    }

    private async Task BotAnswerAsync(Guid bot, TriviaQuestion question, IReadOnlyList<TriviaOption> options,
        ShoutOutBotPolicy.BuzzPlan plan, TimeSpan limit, CancellationToken ct)
    {
        try
        {
            await _clock.Delay(_bots.AnswerDelay(limit), ct);
            int pick = _bots.PickAnswer(plan.Knows, question.Correct, options.Count);
            TryAnswer(bot, options[pick].Id, out _);
        }
        catch (OperationCanceledException)
        {
            // Out of time: counts as wrong.
        }
    }
}
