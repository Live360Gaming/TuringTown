using TuringTown.Models;

namespace TuringTown.Services.Ai;

/// <summary>One of the bot's own cards: the prompt, and what it wrote.</summary>
public sealed record OwnAnswer(string Prompt, string Text);

/// <summary>
/// What a finished round looked like, copied from the public Reveal, so it holds no more than every player saw: the cards,
/// how often each was picked and which were an AI's. Never who wrote one.
/// </summary>
public sealed record RoundOutcome(int Round, string Prompt, IReadOnlyList<RevealedCard> Cards);

/// <summary>
/// Everything one bot is given on a call, and nothing else: its own cards and lines, and what every player can see.
/// <b>No field says whether any other player is a bot, or how many bots there are.</b> Each bot plays as if it were the only
/// AI in the room, so it never looks for, protects or talks about a teammate.
/// </summary>
/// <param name="OtherPlayers">Aliases of the other players (never this bot's own alias).</param>
/// <param name="History">The finished rounds, as the Reveal showed them.</param>
/// <param name="OwnAnswers">This bot's own cards so far, oldest first.</param>
/// <param name="OwnLines">This bot's own latest lines, so it stays consistent.</param>
/// <param name="ChatMaxLength">The longest chat line the game accepts.</param>
public sealed record BotContext(
    BotKey Key,
    string BotAlias,
    int Round,
    IReadOnlyList<string> OtherPlayers,
    IReadOnlyList<RoundOutcome> History,
    IReadOnlyList<OwnAnswer> OwnAnswers,
    IReadOnlyList<ChatLine> OwnLines,
    StyleProfile Style,
    int ChatMaxLength = 200)
{
    /// <summary>
    /// The game night the bot is part of: the games, the public score and highlights (see <see cref="TeamContext"/>).
    /// Null outside a game night. It never says which other seat is a bot.
    /// </summary>
    public TeamContext? Night { get; init; }
}
