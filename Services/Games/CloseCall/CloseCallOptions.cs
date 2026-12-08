namespace TuringTown.Services.Games;

/// <summary>
/// Timings, scoring and bot behaviour for a Close Call game, bound from the optional "CloseCall" section of
/// appsettings.json. Every setting has a default, so the section can be left out.
/// </summary>
public sealed class CloseCallOptions
{
    public const string SectionName = "CloseCall";

    /// <summary>The questions in a game.</summary>
    public int Questions { get; set; } = 5;

    /// <summary>Time to type a guess. It ends early once everyone has guessed.</summary>
    public int GuessSeconds { get; set; } = 30;

    /// <summary>How long the answer and everyone's guesses stay up.</summary>
    public int SpreadSeconds { get; set; } = 10;

    /// <summary>How long the final scores stay up before the night moves on.</summary>
    public int PodiumSeconds { get; set; } = 12;

    /// <summary>Points for the closest guess, the second closest and the third. Equal guesses share a place.</summary>
    public int FirstPoints { get; set; } = 300;
    public int SecondPoints { get; set; } = 200;
    public int ThirdPoints { get; set; } = 100;

    /// <summary>Extra points for a guess that is exactly right.</summary>
    public int ExactBonus { get; set; } = 200;

    /// <summary>When a bot sends its guess.</summary>
    public int BotMinDelayMs { get; set; } = 4000;
    public int BotMaxDelayMs { get; set; } = 20000;

    /// <summary>
    /// How far off a bot is: its guess is the answer times e^(spread × a normal draw), so about two in three bot
    /// guesses land within this fraction of the answer. Bots should play like a person who roughly knows, not like a
    /// lookup.
    /// </summary>
    public double BotSpread { get; set; } = 0.35;

    /// <summary>How often a bot does not guess at all, as people sometimes don't.</summary>
    public double BotSkipChance { get; set; } = 0.1;

    public CloseCallOptions Clone() => (CloseCallOptions)MemberwiseClone();
}
