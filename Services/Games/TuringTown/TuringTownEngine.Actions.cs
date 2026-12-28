namespace TuringTown.Services.Games;

public sealed partial class TuringTownEngine : IHasActions
{
    public IReadOnlyList<GameActionSpec> Actions => TuringTownActions.All;

    /// <summary>
    /// Applies a checked action (see <see cref="GameActionRouter"/>) with the engine's own methods.
    /// </summary>
    public async Task<string?> HandleAsync(GameCommand command, object? payload, CancellationToken ct)
    {
        Guid seat = command.Actor.Seat ?? Guid.Empty;
        switch (command.Action, payload)
        {
            case (TuringTownActions.Answer, TuringTownActions.AnswerPayload p):
                return await SubmitAnswerAsync(seat, p.Text);
            case (TuringTownActions.Pick, TuringTownActions.PickPayload p):
                return await PickAsync(seat, p.CardIds);
            case (TuringTownActions.LockIn, TuringTownActions.PickPayload p):
                return await LockInAsync(seat, p.CardIds);
            case (ChatActions.Send, ChatActions.SendPayload p):
                return await SendChatAsync(seat, p.Text);
            case (ChatActions.Typing, ChatActions.TypingPayload p):
                await SetTypingAsync(seat, p.Typing);
                return null;
            default:
                return GameActionRouter.NotPartOfThisGame;
        }
    }
}
