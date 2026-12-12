using Microsoft.Extensions.Logging;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Storage;

namespace TuringTown.Services.Games;

// The bots: answering the onboarding form (OnboardingFormBuilder writes it), their personas, and their votes. How they
// chat, type and wait their turn is in TuringTownEngine.BotChat.cs.
public sealed partial class TuringTownEngine
{
    private IReadOnlyList<PlayerSeat> BotSeats() => _room.GetSeats().Where(s => s.IsBot && s.Alive).ToArray();

    private async Task BotOnboardingAsync(IReadOnlyList<OnboardingQuestion> questions)
    {
        // What the humans answered, with no ids or names: free text for style, option ids for what they pick.
        OnboardingAnswer[] samples;
        lock (_gate)
        {
            samples = _answers.Values.SelectMany(a => a).ToArray();
            _style = StyleProfile.From(questions, samples);
            // A later game of the night (Shout Out) pitches its trivia at the room's decades.
            if (_style.Eras.Count > 0) _night?.Set(NightFacts.RoomEras, _style.Eras.ToArray());
        }

        await Task.WhenAll(BotSeats().Select(async bot =>
        {
            try
            {
                BotContext context;
                lock (_gate)
                    context = BuildContext(bot, 0);

                IReadOnlyList<OnboardingAnswer> given;
                try
                {
                    given = await _agent.AnswerOnboardingAsync(
                        new OnboardingAnswerRequest(bot.Alias, _room.ContentPolicy, questions, samples, context), _cts.Token);
                }
                catch (Exception ex) when (!_cts.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Room {Room}: a bot's onboarding agent failed, using scripted answers", _room.Code);
                    AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "onboarding"));
                    given = questions.Select(q => ScriptedBotAgent.ScriptedAnswer(q, samples, bot.Id, _random)).ToArray();
                }

                // The same checks as for a human. An invalid answer is replaced, so a bot always has a full persona.
                // A near-copy of a human's answer is replaced too: if it came up in chat, twins would stand out.
                OnboardingAnswer[] answers = new OnboardingAnswer[questions.Count];
                for (int i = 0; i < answers.Length; i++)
                {
                    string id = questions[i].Id;
                    IEnumerable<string?> humanTexts = samples.Where(a => a.QuestionId == id).Select(a => a.Text);
                    OnboardingAnswer? answer = given?.FirstOrDefault(a => a?.QuestionId == id);
                    if (answer?.Text is { } authored)
                        answer = answer with { Text = PromptText.NormalizeDashes(authored) };
                    bool ok = OnboardingAnswerValidator.ValidateOne(questions[i], i + 1, answer, _opt.AnswerMaxLength, out OnboardingAnswer cleaned) is null
                              && !OnboardingAnswerValidator.IsNearCopy(cleaned.Text, humanTexts)
                              && (cleaned.Text is not { Length: > 0 } text || await _contentFilter.IsAllowedAsync(text, _room.ContentPolicy, _cts.Token));

                    if (ok)
                    {
                        answers[i] = cleaned;
                        continue;
                    }

                    AiMetrics.Fallbacks.Add(1, new KeyValuePair<string, object?>("kind", "onboarding_validation"));
                    bool found = false;
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        OnboardingAnswer replacement = ScriptedBotAgent.ScriptedAnswer(questions[i], samples, bot.Id, _random);
                        if (replacement.Text is { } fallbackText)
                            replacement = replacement with { Text = PromptText.NormalizeDashes(fallbackText) };
                        if (OnboardingAnswerValidator.ValidateOne(questions[i], i + 1, replacement, _opt.AnswerMaxLength, out cleaned) is not null
                            || OnboardingAnswerValidator.IsNearCopy(cleaned.Text, humanTexts)
                            || (cleaned.Text is { Length: > 0 } checkedText && !await _contentFilter.IsAllowedAsync(checkedText, _room.ContentPolicy, _cts.Token)))
                            continue;
                        answers[i] = cleaned;
                        found = true;
                        break;
                    }
                    if (!found) throw new ContentUnavailableException();
                }

                lock (_gate)
                {
                    _personas[bot.Id] = ToPersona(questions, answers);
                    _botAnswers[bot.Id] = answers;
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                throw;
            }
            catch (ContentUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Room {Room}: a bot could not answer the onboarding form", _room.Code);
                throw new ContentUnavailableException();
            }
        }));
    }

    /// <summary>
    /// A bot's own answers written out with the question and the chosen option texts, for its prompt.
    /// </summary>
    private static PersonaAnswer[] ToPersona(IReadOnlyList<OnboardingQuestion> questions, IReadOnlyList<OnboardingAnswer> answers) =>
        questions.Select(q =>
        {
            OnboardingAnswer? a = answers.FirstOrDefault(x => x.QuestionId == q.Id);
            return q.Kind == QuestionKind.Text
                ? new PersonaAnswer(q.Text, q.Kind, a?.Text ?? "", [])
                : new PersonaAnswer(q.Text, q.Kind, null, q.Options.Where(o => a?.OptionIds?.Contains(o.Id) == true).Select(o => o.Text).ToArray())
                {
                    Era = q.EraOf(a?.OptionIds)
                };
        }).ToArray();

    /// <summary>
    /// Everything one bot is allowed to know. Call with the gate held. It carries the bot's own persona and lines and
    /// what the Reveal showed everyone: <b>never</b> a role for any other player, nor how many bots there are.
    /// </summary>
    private BotContext BuildContext(PlayerSeat bot, int round)
    {
        IReadOnlyList<PlayerSeat> seats = _room.GetSeats();
        ChatLine[] own = _ownLines.TryGetValue(bot.Id, out List<string>? lines)
            ? lines.TakeLast(_opt.BotOwnLinesContext).Select(t => new ChatLine(bot.Alias, t)).ToArray()
            : [];

        return new BotContext(
            new BotKey(_gameId, bot.Id),
            bot.Alias,
            _personas.GetValueOrDefault(bot.Id, []),
            round,
            seats.Where(s => s.Alive && s.Id != bot.Id).Select(s => s.Alias).ToArray(),
            _history.ToArray(),
            own,
            // Round 0 is the bot's own form, which may model the humans' answers. After that, style numbers only.
            round == 0 ? _style : _style.WithoutAnswers(),
            _opt.ChatMaxLength)
        {
            Night = _night?.Snapshot()
        };
    }

    private async Task BotVoteAsync(PlayerSeat bot, int round, CancellationToken ct)
    {
        try
        {
            await _clock.Delay(GameClock.RandomDelay(_opt.BotVoteMinDelayMs, _opt.BotVoteMaxDelayMs, _random), ct);

            VoteRequest request;
            lock (_gate)
            {
                // A bot is never told who is human and who is a bot, not even its teammate: it may vote for any
                // living player but itself, and may well pick the other bot without knowing.
                VoteCandidate[] candidates = _room.GetSeats()
                    .Where(s => s.Alive && s.Id != bot.Id)
                    .Select(s => new VoteCandidate(s.Id, s.Alias))
                    .ToArray();
                BotContext context = BuildContext(bot, round);
                request = new VoteRequest(bot.Alias, _room.ContentPolicy, round, candidates, _roundKind == RoundKind.RapidFire ? RapidLines() : RecentLines(), context);
            }

            Guid? choice = await _agent.CastVoteAsync(request, ct);
            if (choice is { } id && request.Candidates.All(c => c.Id != id)) choice = null;
            await _clock.WhenRunning(ct);

            lock (_gate)
            {
                if (_room.State.Stage != TuringTownStages.Voting) return;
                _votes[bot.Id] = choice;
            }

            await UpdateProgressAsync();
        }
        catch (OperationCanceledException)
        {
            // The vote ended before this bot cast its own.
        }
        catch (Exception ex)
        {
            // A bot that cannot decide abstains, so the vote is not held up waiting for it.
            _logger.LogWarning(ex, "Room {Room}: a bot's vote failed, it abstains", _room.Code);

            lock (_gate)
            {
                if (_room.State.Stage == TuringTownStages.Voting) _votes[bot.Id] = null;
            }

            await UpdateProgressAsync();
        }
    }
}
