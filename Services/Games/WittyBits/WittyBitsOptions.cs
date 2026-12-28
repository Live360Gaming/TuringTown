namespace TuringTown.Services.Games;

/// <summary>
/// Timings and scoring for a Witty Bits game, bound from the optional "WittyBits" section of appsettings.json.
/// See docs/witty-bits.md.
/// </summary>
public sealed class WittyBitsOptions
{
    public const string SectionName = "WittyBits";

    /// <summary>Safety limit for the tutorial. The host normally ends it earlier.</summary>
    public int TutorialMaxSeconds { get; set; } = 30;

    /// <summary>Time to write both answers in a paired round.</summary>
    public int WritingSeconds { get; set; } = 75;

    /// <summary>Time to write the one Last Bit answer.</summary>
    public int LastBitWritingSeconds { get; set; } = 50;

    public int MatchupSeconds { get; set; } = 25;
    public int MatchupResultSeconds { get; set; } = 6;
    public int ResultsSeconds { get; set; } = 15;

    /// <summary>Paired rounds before the Last Bit. Round <i>n</i> scores <i>n</i> times the points.</summary>
    public int PairRounds { get; set; } = 2;

    public int AnswerMaxLength { get; set; } = 80;

    /// <summary>Points a matchup is worth in round 1, shared by vote: an answer with 3 of 4 votes gets 750.</summary>
    public int MatchupPoints { get; set; } = 1000;

    /// <summary>Extra points (times the round) for an answer that gets every vote.</summary>
    public int SweepBonus { get; set; } = 250;

    /// <summary>Points (times the round) for the only answer in a matchup, when the other player did not answer.</summary>
    public int ForfeitPoints { get; set; } = 500;

    /// <summary>Points per vote in the Last Bit.</summary>
    public int LastBitPointsPerVote { get; set; } = 400;

    /// <summary>Bots take a random time to write, like people (the agent's own time counts towards it).</summary>
    public int BotAnswerMinDelayMs { get; set; } = 6000;
    public int BotAnswerMaxDelayMs { get; set; } = 25000;

    public int BotVoteMinDelayMs { get; set; } = 2000;
    public int BotVoteMaxDelayMs { get; set; } = 9000;

    /// <summary>The chat (open while writing, voting and looking at a vote's result): longest message, and the shortest gap between two of one player's.</summary>
    public int ChatMaxLength { get; set; } = 200;
    public int ChatMinIntervalMs { get; set; } = 1500;

    /// <summary>How many messages a refreshed client gets back.</summary>
    public int TranscriptLimit { get; set; } = 200;

    /// <summary>
    /// A bot says at most this many lines in one Writing or Matchup stage, and after its first only once a human has
    /// spoken since its last line, so the bots never fill a quiet room on their own.
    /// </summary>
    public int BotChatLinesPerStage { get; set; } = 2;

    /// <summary>The chance (0-100) that a bot says anything at all in a stage, so not every bot pipes up every time.</summary>
    public int BotChatChancePercent { get; set; } = 60;

    /// <summary>How long a bot waits before a line (a human's message cuts it to the reply delay).</summary>
    public int BotChatMinDelayMs { get; set; } = 5000;
    public int BotChatMaxDelayMs { get; set; } = 18000;

    /// <summary>How long a bot reads before it answers a human's message.</summary>
    public int BotChatReplyMinDelayMs { get; set; } = 1500;
    public int BotChatReplyMaxDelayMs { get; set; } = 5000;

    /// <summary>How long a bot shows as typing: this per character, up to the cap.</summary>
    public int BotTypingMsPerChar { get; set; } = 90;
    public int BotTypingMaxMs { get; set; } = 3500;

    /// <summary>How many of the bots' answers and chat lines in a hundred get a typing slip (see <see cref="Ai.BotTyping"/>). 0 turns slips off.</summary>
    public int BotAnswerTypoPercent { get; set; } = 5;
    public int BotChatTypoPercent { get; set; } = 12;

    /// <summary>How many recent chat lines a bot is shown.</summary>
    public int BotChatContextLines { get; set; } = 15;

    /// <summary>The narrator says something about the room's favourite answer, with the result on the TV.</summary>
    public bool Narrator { get; set; } = true;

    /// <summary>How much longer a result stays up when the narrator has a line, to read it.</summary>
    public int NarratorExtraSeconds { get; set; } = 2;

    /// <summary>How much longer again when the spoken clean-sweep gag comes first.</summary>
    public int NarratorSweepExtraSeconds { get; set; } = 4;

    /// <summary>How long a result waits, once the vote is over, for a line that is still being written.</summary>
    public int NarratorWaitMs { get; set; } = 1500;

    /// <summary>
    /// How long a result waits for the narrator's line to be read aloud (only with <c>Speech:Provider</c> on). A line that is
    /// not ready by then is only shown.
    /// </summary>
    public int NarratorSpeechWaitMs { get; set; } = 2000;

    /// <summary>How often (0-100) the narrator quotes the answer with a canned remark when it has no line of its own.</summary>
    public int CannedQuipPercent { get; set; } = 30;

    public WittyBitsOptions Clone() => (WittyBitsOptions)MemberwiseClone();
}
