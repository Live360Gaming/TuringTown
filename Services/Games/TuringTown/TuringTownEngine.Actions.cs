using TuringTown.Models;

namespace TuringTown.Services.Games;

public sealed partial class TuringTownEngine : IHasActions
{
    public IReadOnlyList<GameActionSpec> Actions => TuringTownActions.All;

    /// <summary>
    /// Applies a checked action (see <see cref="GameActionRouter"/>) with the engine's own methods (onboarding in the
    /// main file; the show, chat and voting in their partials). Bots call those directly.
    /// </summary>
    public async Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct)
    {
        Guid seat = command.Actor.Seat ?? Guid.Empty;
        switch (command.Action, payload)
        {
            case (TuringTownActions.Onboarding, TuringTownActions.OnboardingPayload p):
                return await SubmitOnboardingAsync(seat, p.Answers);
            case (TuringTownActions.RapidAnswer, TuringTownActions.RapidAnswerPayload p):
                return await SubmitRapidAnswerAsync(seat, p.QuestionId, p.Text);
            case (TuringTownActions.HotTopic, TuringTownActions.TextPayload p):
                return await SubmitHotTopicAsync(seat, p.Text);
            case (TuringTownActions.TransitionDone, TuringTownActions.TransitionPayload p):
                return TransitionDone(p.Beat);
            case (TuringTownActions.ChatSend, TuringTownActions.TextPayload p):
                return await SendChatAsync(seat, p.Text);
            case (TuringTownActions.ChatTyping, TuringTownActions.TypingPayload p):
                await SetTypingAsync(seat, p.Typing);
                return null;
            case (TuringTownActions.Vote, TuringTownActions.VotePayload p):
                return await CastVoteAsync(seat, p.Target);
            default:
                return GameActionRouter.NotPartOfThisGame;
        }
    }
}
