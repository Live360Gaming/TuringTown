using System.ComponentModel.DataAnnotations;

namespace TuringTown.Services.Games;

/// <summary>
/// Timings and limits for a Turing Town game, bound from the "TuringTown" section of appsettings.json.
/// Every value has a default, so the section is optional.
/// </summary>
public sealed class TuringTownOptions
{
    public const string SectionName = "TuringTown";

    /// <summary>The points the winning side adds to its team total when <see cref="WinPoints"/> is not set.</summary>
    public const int DefaultWinPoints = 1000;

    /// <summary>
    /// The points the winning side adds to its team total. When it is not set, the older key
    /// <c>GameNight:TuringTownWinPoints</c> is read, then <see cref="DefaultWinPoints"/>.
    /// </summary>
    public int? WinPoints { get; set; }

    /// <summary>Safety limit for the hook. The host normally ends it after a few seconds.</summary>
    public int TutorialMaxSeconds { get; set; } = 30;

    /// <summary>How long a stage waits for a player who just dropped before it goes on without them.</summary>
    public int DropGraceSeconds { get; set; } = 5;

    /// <summary>How many rounds a game has. The last one also decides who wins.</summary>
    public int Rounds { get; set; } = 4;

    /// <summary>Time to answer the prompt. Ends early once everyone has.</summary>
    public int WritingSeconds { get; set; } = 40;

    /// <summary>The first round with a chat in its Lineup. Before it, players only pick.</summary>
    public int ChatFromRound { get; set; } = 2;

    /// <summary>The Lineup of a round with no chat, of one with a chat, and of the last one.</summary>
    public int QuietLineupSeconds { get; set; } = 45;

    /// <inheritdoc cref="QuietLineupSeconds"/>
    public int LineupSeconds { get; set; } = 70;

    /// <inheritdoc cref="QuietLineupSeconds"/>
    public int FinalLineupSeconds { get; set; } = 80;

    /// <summary>
    /// How likely a round is to have two AI's cards rather than one. Unless this is 0 or 100, every game has rounds of both
    /// kinds. Nobody is told which is which.
    /// </summary>
    [Range(0, 100)]
    public int TwoAiRoundPercent { get; set; } = 50;

    public int RevealSeconds { get; set; } = 12;
    public int ResultsSeconds { get; set; } = 25;

    /// <summary>
    /// What a round is worth: to a player for each AI's card they pick, at full speed. The round before the last is worth
    /// twice this, and the last one three times.
    /// </summary>
    public int RoundPoints { get; set; } = 250;

    /// <summary>A right pick pays in full for this long, so nobody has to tap before they have read the cards.</summary>
    public int FullPointsMs { get; set; } = 5000;

    /// <summary>From then on it pays less every second, down to this share of its value when the time runs out.</summary>
    [Range(0, 100)]
    public int LeastPointsPercent { get; set; } = 20;

    /// <summary>
    /// What each wrong pick costs, as a share of the round's value, and the same with one or two players: there are so few
    /// cards then that picking them all would pay at anything less.
    /// </summary>
    [Range(0, 100)]
    public int WrongPickPercent { get; set; } = 50;

    /// <inheritdoc cref="WrongPickPercent"/>
    [Range(0, 100)]
    public int WrongPickPercentForTwo { get; set; } = 100;

    /// <summary>
    /// When the night has a Saboteur (a human secretly playing for the AI, see <c>RoomSettings.Saboteur</c>), the AI earns
    /// these for the Saboteur's card being the most picked one of a round (once per game), and for it being the card the last
    /// round accuses (which also loses Turing Town for the humans). It gives every human a reason to write like a robot.
    /// </summary>
    public int SaboteurSuspectPoints { get; set; } = 150;

    /// <inheritdoc cref="SaboteurSuspectPoints"/>
    public int SaboteurEliminatedPoints { get; set; } = 500;

    /// <summary>A copy, so one game can be tuned (for example by the agent it runs on) without changing the shared settings.</summary>
    public TuringTownOptions Clone() => (TuringTownOptions)MemberwiseClone();

    /// <summary>What <paramref name="round"/> is worth (see <see cref="RoundPoints"/>).</summary>
    public int ValueOf(int round) => RoundPoints * (round >= Rounds ? 3 : round == Rounds - 1 ? 2 : 1);

    /// <summary>The points of <paramref name="round"/> with <paramref name="humans"/> human players.</summary>
    internal CardScoring.Rules RulesOf(int round, int humans)
    {
        int value = ValueOf(round);
        return new CardScoring.Rules(value, value * (humans <= 2 ? WrongPickPercentForTwo : WrongPickPercent) / 100, LeastPointsPercent / 100.0);
    }

    /// <summary>The longest answer a card can hold.</summary>
    public int AnswerMaxLength { get; set; } = 80;

    public int ChatMaxLength { get; set; } = 200;

    /// <summary>Minimum gap between one player's chat messages.</summary>
    public int ChatMinIntervalMs { get; set; } = 1500;

    /// <summary>
    /// A bot writes once half the humans have, after a pause in this range, so its card can fit in with theirs.
    /// </summary>
    public int BotAnswerMinDelayMs { get; set; } = 2000;
    public int BotAnswerMaxDelayMs { get; set; } = 7000;

    /// <summary>With this long left to write a bot stops waiting for the humans and answers.</summary>
    public int BotAnswerLatestMs { get; set; } = 14000;

    /// <summary>
    /// When a bot shows as having locked in. It only moves the count on the screen (it is never tallied), so that the
    /// count does not say how many bots there are.
    /// </summary>
    public int BotPickMinDelayMs { get; set; } = 6000;
    public int BotPickMaxDelayMs { get; set; } = 25000;

    /// <summary>How many lines each bot may post per Lineup.</summary>
    public int BotMessagesPerRound { get; set; } = 2;

    /// <summary>Bots wait a random time in this range before each chat line, so they type like people.</summary>
    public int BotChatMinDelayMs { get; set; } = 4000;
    public int BotChatMaxDelayMs { get; set; } = 12000;

    /// <summary>A bot "types" for this long per character before its line appears, up to <see cref="BotTypingMaxMs"/>.
    /// "Typing" is shown only once the line exists, so a bot that ends up saying nothing never shows as typing.</summary>
    public int BotTypingMsPerChar { get; set; } = 120;

    public int BotTypingMaxMs { get; set; } = 9000;

    /// <summary>How many of the bots' cards and chat lines in a hundred get a typing slip (see <see cref="Ai.BotTyping"/>). 0 turns slips off.</summary>
    public int BotCardTypoPercent { get; set; } = 15;
    public int BotChatTypoPercent { get; set; } = 12;

    /// <summary>
    /// In the last this-many milliseconds of the chat a bot starts no new line: getting one from the model takes a few
    /// seconds, and a line still being written when the timer runs out is lost.
    /// </summary>
    public int BotLastLineMs { get; set; } = 6000;

    /// <summary>
    /// A line that is ready near the end of the chat has its typing shortened so it is posted at least this long before
    /// the timer runs out, instead of being cut off mid-typing.
    /// </summary>
    public int BotEndMarginMs { get; set; } = 1000;

    /// <summary>
    /// Percent of @mentions a bot does not answer at once: it gets to them on its next normal turn instead (answering
    /// every mention immediately is a tell).
    /// </summary>
    public int BotMentionIgnorePercent { get; set; } = 15;

    /// <summary>
    /// When true a bot never says much more than the humans do (at most about 1.3x a human's lines this round, so
    /// nothing until a human has typed, unless it is @mentioned), still capped by <see cref="BotMessagesPerRound"/>. Left unset it is on for a game that runs on
    /// the real AI and off for the scripted bots.
    /// </summary>
    public bool? BotPaceToHumans { get; set; }

    /// <summary>How many of its own latest lines a bot is shown, so it stays consistent.</summary>
    public int BotOwnLinesContext { get; set; } = 5;

    /// <summary>
    /// Most players one message may @mention (more are ignored), so a message cannot be used to spam everyone.
    /// </summary>
    public int MaxMentionsPerMessage { get; set; } = 3;

    /// <summary>
    /// A bot that is @mentioned answers after a short pause in this range, instead of waiting for its usual turn.
    /// </summary>
    public int BotMentionReplyMinDelayMs { get; set; } = 1500;
    public int BotMentionReplyMaxDelayMs { get; set; } = 5000;

    /// <summary>How many recent chat lines a bot is shown when it decides what to say.</summary>
    public int BotContextLines { get; set; } = 25;

    /// <summary>The most chat lines kept for late joiners and bot context.</summary>
    public int TranscriptLimit { get; set; } = 300;
}
