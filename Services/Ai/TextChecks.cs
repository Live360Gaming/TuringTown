using System.Text.RegularExpressions;

namespace TuringTown.Services.Ai;

/// <summary>
/// Checks every game runs on text a model wrote (questions, prompts, trivia) before players see it. Players stay
/// anonymous, so nothing may ask for or offer a name or a personal detail.
/// </summary>
public static partial class TextChecks
{
    [GeneratedRegex(@"\b(your (full |real |first |last |sur)?name|how old|your age|birthday|where (do|did) you (live|work|go)|your (home )?address|(phone|cell|mobile) (number|no\.?)|your (e-?mail|socials?|social media|user ?name|instagram|insta|tiktok|snapchat|handle)|e-?mail address|(social media|instagram|insta|tiktok|snapchat) (handle|account|name)|user ?name is|which school|where do you work|years? old|your (job|city|town|school|employer)|job title|which (city|town)|\d{1,2}\s*-\s*\d{1,2}\s*(years|yrs)?|grade \d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalDetail { get; }

    /// <summary>True when the text asks for a name, age, place, school, workplace or contact detail.</summary>
    public static bool AsksForPersonalDetail(string text) => PersonalDetail.IsMatch(text);
}
