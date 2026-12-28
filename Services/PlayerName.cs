using System.Globalization;
using TuringTown.Services.Games;

namespace TuringTown.Services;

/// <summary>
/// The name a player may give when they join. It is shown at the night's Finale and nowhere before it: bots have none, so a
/// name (or a missing one) seen earlier would tell the room who is human. See "The secret" in docs/game-flow.md.
/// </summary>
public static class PlayerName
{
    public const int MaxLength = 20;

    /// <summary>
    /// Tidies <paramref name="text"/>. False when it may not be used: too long, or a link or contact details. A blank one is fine:
    /// <paramref name="name"/> is then null.
    /// </summary>
    public static bool TryRead(string? text, out string? name)
    {
        // Invisible format characters (text direction, zero width) could garble the TV or make a name look blank.
        string visible = new([.. (text ?? "").Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format)]);
        ChatCheck check = ChatFilter.Check(visible, MaxLength, out string clean);
        name = check == ChatCheck.Empty ? null : clean;
        // The chat refuses "call me Al"; here that is only a name.
        return check is ChatCheck.Ok or ChatCheck.Empty or ChatCheck.IntroducesName;
    }
}
