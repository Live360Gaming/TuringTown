namespace TuringTown.Models;

/// <summary>A Witty Bits prompt and the players who answer it (two in rounds 1 and 2, everyone in the Last Bit).</summary>
public readonly record struct WittyAssignment(string PromptId, string Text, IReadOnlyList<Guid> PlayerIds);

/// <summary>Data for the Witty Bits Writing stage. Answers are never in it.</summary>
public readonly record struct WritingData(int Round, bool LastBit, IReadOnlyList<WittyAssignment> Assignments);

/// <summary>
/// One answer in a matchup, without its author. <paramref name="Missing"/> marks a player who did not answer: it
/// cannot be voted for.
/// </summary>
public readonly record struct WittyEntry(string Id, string Text, bool Missing);

/// <summary>
/// Data for a Witty Bits Matchup. <paramref name="Authors"/> are the players who wrote these answers and so cannot
/// vote (for the Last Bit that is everyone, and a player just cannot vote for their own answer). Which author wrote
/// which answer is only told in the result.
/// </summary>
public readonly record struct MatchupData(
    int Round,
    bool LastBit,
    int Index,
    int Count,
    string Prompt,
    IReadOnlyList<WittyEntry> Answers,
    IReadOnlyList<Guid> Authors);

/// <summary>An answer with its author, votes and points, once the matchup is over.</summary>
public readonly record struct WittyEntryResult(string Id, string Text, bool Missing, Guid AuthorId, string Alias, int Votes, int Points, bool Sweep);

/// <summary>
/// Data for a Witty Bits MatchupResult. <paramref name="Quip"/> is the narrator's line about the room's favourite answer, or null,
/// and <paramref name="QuipAnswerId"/> the answer it is about (one of them, in a tie). With <paramref name="QuipAfterGag"/> the
/// clean-sweep gag is spoken first, and the stage is longer for it. <paramref name="QuipSpeech"/> is the line read aloud
/// (<c>GET /api/speech/{id}</c>), or null when it is only shown.
/// </summary>
public readonly record struct MatchupResultData(
    int Round,
    bool LastBit,
    int Index,
    int Count,
    string Prompt,
    IReadOnlyList<WittyEntryResult> Answers,
    string? Quip = null,
    string? QuipAnswerId = null,
    bool QuipAfterGag = false,
    string? QuipSpeech = null);

/// <summary>Data for the Witty Bits Results stage: everyone's points this game, by alias.</summary>
public readonly record struct WittyResultsData(IReadOnlyList<Standing> Standings);
