using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Services.Games;

/// <summary>
/// Writes a Turing Town game's onboarding form: the question generator's, checked (<see cref="QuestionValidator"/>,
/// the content filter, one mature question in a mature room), or else one from <see cref="BuiltInQuestions"/> that
/// passes the same checks. Throws <see cref="TuringTownEngine.ContentUnavailableException"/> when not even those pass.
/// </summary>
internal sealed class OnboardingFormBuilder(
    IQuestionGenerator generator, IContentFilter contentFilter, QuestionMix mix, IRandomSource random, ILogger logger, RoomCode room)
{
    public async Task<IReadOnlyList<OnboardingQuestion>> BuildAsync(ContentPolicy policy, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<OnboardingQuestion> questions =
                await generator.GenerateAsync(new QuestionRequest(policy, mix), ct);

            string? problem = QuestionValidator.Problem(questions, policy, mix);
            if (problem is null && !await AllowedAsync(questions, policy, ct))
                problem = "blocked by the content filter";
            if (problem is null)
            {
                problem = "a mature room got no mature question and no built-in replacement passed";
                if (policy.FamilyFriendly || questions.Count == 0 || questions.Any(q => q.Mature))
                    return questions;

                OnboardingQuestion[] adjusted = questions.ToArray();
                using CancellationTokenSource toneSearch = CancellationTokenSource.CreateLinkedTokenSource(ct);
                toneSearch.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    Dictionary<string, bool> checkedTexts = [];
                    for (int i = 0; i < adjusted.Length; i++)
                    {
                        // An era question keeps its place: a plain single choice in its stead would break the mix.
                        if (adjusted[i].IsEra) continue;
                        foreach (OnboardingQuestion candidate in BuiltInQuestions.QuestionCandidates(policy, adjusted[i].Kind, matureOnly: true, random))
                        {
                            OnboardingQuestion replacement = candidate with { Id = adjusted[i].Id };
                            if (!QuestionValidator.IsValid([replacement], policy, 1) || !await AllowedAsync([replacement], policy, toneSearch.Token, checkedTexts)) continue;
                            adjusted[i] = replacement;
                            AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "question_tone"));
                            return adjusted;
                        }
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "validation"));
            logger.LogWarning("Room {Room}: the generated onboarding questions failed validation ({Problem}), using the built-in ones", room, problem);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "error"));
            logger.LogWarning(ex, "Room {Room}: could not get onboarding questions from the agent, using the built-in ones", room);
        }

        AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "question_validation"));
        QuestionKind?[] matureKinds = policy.FamilyFriendly || mix.Total == 0
            ? [null]
            : new[] { (QuestionKind.Text, mix.Text), (QuestionKind.SingleChoice, mix.SingleChoice), (QuestionKind.MultiChoice, mix.MultiChoice) }
                .Where(x => x.Item2 > 0).Select(x => (QuestionKind?)x.Item1).ToArray();
        using CancellationTokenSource search = CancellationTokenSource.CreateLinkedTokenSource(ct);
        search.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Dictionary<string, bool> checkedTexts = [];
                foreach (QuestionKind? matureKind in matureKinds)
                {
                    IReadOnlyList<OnboardingQuestion>? fallback = await BuiltInFormAsync(policy, matureKind, search.Token, checkedTexts);
                    if (fallback is not null) return fallback;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        AiMetrics.QuestionFailures.Add(1, new KeyValuePair<string, object?>("reason", "exhausted"));
        throw new TuringTownEngine.ContentUnavailableException();
    }

    private async Task<IReadOnlyList<OnboardingQuestion>?> BuiltInFormAsync(
        ContentPolicy policy, QuestionKind? matureKind, CancellationToken ct, Dictionary<string, bool> checkedTexts)
    {
        List<OnboardingQuestion> result = [];
        foreach ((QuestionKind kind, int count) in new[]
                 {
                     (QuestionKind.Text, mix.Text),
                     (QuestionKind.SingleChoice, mix.SingleChoice),
                     (QuestionKind.MultiChoice, mix.MultiChoice)
                 })
        {
            if (count <= 0) continue;
            List<OnboardingQuestion> accepted = [];
            IReadOnlyList<OnboardingQuestion> candidates = BuiltInQuestions.QuestionCandidates(policy, kind, kind == matureKind, random);
            foreach (OnboardingQuestion candidate in candidates)
            {
                OnboardingQuestion question = candidate with { Id = "candidate" };
                if (QuestionValidator.IsValid([question], policy, 1) && await AllowedAsync([question], policy, ct, checkedTexts))
                    accepted.Add(question);
                if (accepted.Count >= count) break;
            }

            if (accepted.Count == 0) return null;
            for (int i = 0; i < count; i++) result.Add(accepted[i % accepted.Count]);
        }

        List<OnboardingQuestion> eras = [];
        if (mix.Era > 0)
        {
            foreach (OnboardingQuestion candidate in BuiltInQuestions.EraCandidates(random))
            {
                OnboardingQuestion question = candidate with { Id = "candidate" };
                if (QuestionValidator.IsValid([question], policy, 1) && await AllowedAsync([question], policy, ct, checkedTexts))
                    eras.Add(question);
                if (eras.Count >= mix.Era) break;
            }
            if (eras.Count == 0) return null;
            for (int i = 0; i < mix.Era; i++) result.Add(eras[i % eras.Count]);
        }

        OnboardingQuestion[] form = random.Shuffled(result)
            .Select((q, i) => q with { Id = $"q{i + 1}" }).ToArray();
        return QuestionValidator.IsValid(form, policy, mix) ? form : null;
    }

    /// <summary>
    /// Generated text is shown to every player, so it passes the same content filter as chat.
    /// </summary>
    public async Task<bool> AllowedAsync(
        IReadOnlyList<OnboardingQuestion> questions, ContentPolicy policy, CancellationToken ct, Dictionary<string, bool>? checkedTexts = null)
    {
        async Task<bool> Allowed(string text)
        {
            ct.ThrowIfCancellationRequested();
            if (checkedTexts is not null && checkedTexts.TryGetValue(text, out bool cached)) return cached;
            bool allowed = await contentFilter.IsAllowedAsync(text, policy, ct);
            if (checkedTexts is not null) checkedTexts[text] = allowed;
            return allowed;
        }

        foreach (OnboardingQuestion q in questions)
        {
            if (!await Allowed(q.Text)) return false;
            foreach (QuestionOption option in q.Options)
                if (!await Allowed(option.Text)) return false;
        }
        return true;
    }
}
