using TuringTown.Models;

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

    /// <summary>Safety limit for the tutorial. The host normally ends it earlier.</summary>
    public int TutorialMaxSeconds { get; set; } = 180;

    public int OnboardingSeconds { get; set; } = 60;
    public int DiscussionSeconds { get; set; } = 120;

    public int VotingSeconds { get; set; } = 30;
    public int RevealSeconds { get; set; } = 8;
    public int ResultsSeconds { get; set; } = 30;

    /// <summary>The five public questions. 0 skips them and the vote on them.</summary>
    public int RapidFireSeconds { get; set; } = 120;

    /// <summary>Time to answer the hot topic. 0 skips the hot seat.</summary>
    public int HotTopicSeconds { get; set; } = 40;

    /// <summary>The discussion about the hot seat.</summary>
    public int HotSeatSeconds { get; set; } = 60;

    /// <summary>How often, in a hundred, the hot seat shows another player's answer.</summary>
    public int HotSeatSwapPercent { get; set; } = 75;

    /// <summary>The longest a transition waits for the TV. 0 turns transitions off.</summary>
    public int TransitionMaxSeconds { get; set; } = 15;

    public int BotRapidMinDelayMs { get; set; } = 25000;
    public int BotRapidMaxDelayMs { get; set; } = 80000;
    public int BotTopicMinDelayMs { get; set; } = 6000;
    public int BotTopicMaxDelayMs { get; set; } = 20000;

    /// <summary>
    /// What round 1 is worth. Each round doubles it (100, 200, 400 ...). The round's value goes to the side that gains from
    /// its top suspect: the humans if that player is a bot, otherwise the AI team. A tie earns nobody anything.
    /// </summary>
    public int RoundPoints { get; set; } = 100;

    /// <summary>How many onboarding questions of each kind a game asks (a fixed mix, so the form length is predictable).</summary>
    public int TextQuestions { get; set; } = 1;
    public int SingleChoiceQuestions { get; set; } = 1;
    public int MultiChoiceQuestions { get; set; } = 1;

    /// <summary>
    /// Era questions ("Which cartoon did you grow up with?"): single choices whose options each point to a decade. They
    /// never ask an age; the answers only tell the bots roughly when the room grew up (see <see cref="Eras"/>).
    /// </summary>
    public int EraQuestions { get; set; } = 1;

    /// <summary>
    /// With at least <see cref="ImposterMinHumans"/> humans, one of them is secretly the Imposter: they score personal
    /// points for being suspected (<see cref="ImposterSuspectPoints"/>, the first vote's top suspect) and voted out in the
    /// final (<see cref="ImposterEliminatedPoints"/>), which still loses Turing Town for the humans. It gives every human a
    /// reason to act odd, so comparing phones across the room proves nothing.
    /// </summary>
    public bool Imposter { get; set; } = true;
    public int ImposterMinHumans { get; set; } = 3;
    public int ImposterSuspectPoints { get; set; } = 300;
    public int ImposterEliminatedPoints { get; set; } = 1000;

    /// <summary>A copy, so one game can be tuned (for example by the agent it runs on) without changing the shared settings.</summary>
    public TuringTownOptions Clone() => (TuringTownOptions)MemberwiseClone();

    public QuestionMix Mix => new(TextQuestions, SingleChoiceQuestions, MultiChoiceQuestions, EraQuestions);

    public int QuestionCount => Mix.Total;

    public int AnswerMaxLength { get; set; } = 300;

    public int ChatMaxLength { get; set; } = 200;

    /// <summary>Minimum gap between one player's chat messages.</summary>
    public int ChatMinIntervalMs { get; set; } = 1500;

    /// <summary>Cost control: how many lines each bot may post per discussion.</summary>
    public int BotMessagesPerRound { get; set; } = 5;

    /// <summary>Bots wait a random time in this range before each chat line, so they type like people.</summary>
    public int BotChatMinDelayMs { get; set; } = 4000;
    public int BotChatMaxDelayMs { get; set; } = 12000;

    /// <summary>A bot "types" for this long per character before its line appears, up to <see cref="BotTypingMaxMs"/>.
    /// "Typing" is shown only once the line exists, so a bot that ends up saying nothing never shows as typing.</summary>
    public int BotTypingMsPerChar { get; set; } = 120;

    public int BotTypingMaxMs { get; set; } = 4000;

    /// <summary>
    /// In the last this-many milliseconds of the discussion a bot starts no new line: getting one from the model takes a few
    /// seconds, and a line still being written when the timer runs out is lost. Instead it just shows the typing animation
    /// until the end and sends nothing, like a person caught mid-sentence by the timer.
    /// </summary>
    public int BotLastLineMs { get; set; } = 6000;

    /// <summary>
    /// A line that is ready near the end of the discussion has its typing shortened so it is posted at least this long before
    /// the timer runs out, instead of being cut off mid-typing.
    /// </summary>
    public int BotEndMarginMs { get; set; } = 1000;

    /// <summary>
    /// Percent of @mentions a bot does not answer at once: it gets to them on its next normal turn instead (answering
    /// every mention immediately is a tell).
    /// </summary>
    public int BotMentionIgnorePercent { get; set; } = 15;

    /// <summary>
    /// When true a bot never says much more than the humans do (at most about 1.3x a human's lines this round, and
    /// always at least one), still capped by <see cref="BotMessagesPerRound"/>. Left unset it is on for a game that runs on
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

    public int BotVoteMinDelayMs { get; set; } = 3000;
    public int BotVoteMaxDelayMs { get; set; } = 15000;

    /// <summary>How many recent chat lines a bot is shown when it decides what to say or who to vote for.</summary>
    public int BotContextLines { get; set; } = 25;

    /// <summary>The most chat lines kept for late joiners and bot context.</summary>
    public int TranscriptLimit { get; set; } = 300;
}
