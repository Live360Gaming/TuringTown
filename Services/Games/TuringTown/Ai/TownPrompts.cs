using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// The built-in prompts of Turing Town (opinions and small stories, never trivia) and the answers a scripted bot gives to
/// them. Used offline, while the AI host is still writing, and whenever what it wrote cannot be used.
/// </summary>
public static class TownPrompts
{
    /// <summary>The longest prompt a phone and the TV can show.</summary>
    public const int MaxLength = 120;

    /// <summary>A prompt with answers a person might give, in mixed lengths and moods.</summary>
    internal sealed record Prompt(string Text, bool Mature, string[] Answers);

    private static readonly Prompt[] Family =
    [
        new("What is the most overrated food, and why?", false,
            ["avocado toast, its just mushy bread", "Sushi. there I said it", "pumpkin spice everything", "kale", "Brunch. its breakfast but expensive", "cupcakes, way too much frosting"]),
        new("What is a hot take you will defend forever?", false,
            ["cold pizza beats hot pizza", "Cats are better than dogs", "socks with sandals are comfy", "winter is the best season", "breakfast for dinner is elite", "movies are way too long now"]),
        new("What is something everyone loves that you just do not get?", false,
            ["camping. why sleep on the ground", "Coffee, tastes like burnt water", "theme parks, too many lines", "the beach, sand gets everywhere", "superhero movies", "escape rooms"]),
        new("Which chore is secretly the worst, and why?", false,
            ["folding laundry, it never ends", "Dishes because of the soggy food bits", "vacuuming the stairs", "putting clothes away. I just wont", "emptying the dishwasher for some reason"]),
        new("What is a small thing that instantly ruins your mood?", false,
            ["stubbing my toe", "When the wifi drops", "wet socks", "forgetting my headphones", "slow walkers", "a song getting cut off"]),
        new("What do you think is the most useless invention?", false,
            ["self checkout lol", "Those tiny drink umbrellas", "smart fridges", "auto play videos", "selfie sticks", "white sneakers"]),
        new("What is a snack combo that sounds weird but is actually great?", false,
            ["fries dipped in a milkshake", "Apples and peanut butter", "popcorn with chocolate chips", "pickles and chips", "cheese on apple pie", "pretzels in ice cream"]),
        new("What is something you were weirdly proud of as a kid?", false,
            ["my rock collection", "Tying my shoes first in class", "a perfect spelling test", "my bike skills", "staying up til midnight once", "my sticker book"]),
        new("Describe your morning in five words or less", false,
            ["snooze snooze snooze panic coffee", "slow start, cold toast", "forgot my keys again", "woke up, regretted it", "cereal and doom scrolling"]),
        new("What is the most pointless thing you own?", false,
            ["a drawer of dead batteries", "a bread maker lol", "three phone cases, no phone for them", "a single roller skate", "so many tote bags"]),
        new("What have you lied about for no good reason?", false,
            ["said I had seen a movie, now its too late", "being on my way. I was in the shower", "that I read the instructions", "liking a haircut", "told someone I love hiking"]),
        new("What is in your fridge that should be gone by now?", false,
            ["half an onion from who knows when", "a jar with two olives", "mystery tub at the back", "Soup. dont ask", "lettuce thats mostly water"]),
        new("What do you pretend to understand but really do not?", false,
            ["wine, I just nod", "how planes stay up", "the rules of cricket", "Taxes", "my own phone bill"]),
        new("What is a pointless rule you live by?", false,
            ["volume has to be an even number", "never take the front one on the shelf", "No phone before tea", "same mug every day", "odd socks are fine, inside out is not"]),
        new("What is the pettiest reason you went off someone?", false,
            ["clapped when the plane landed", "chewing ice", "took the last slice, didnt ask", "Walked too slow", "said they dont like dogs"]),
        new("What did you waste money on recently?", false,
            ["gym pass, went twice", "a candle that smells like soap", "delivery for one coffee", "Phone game gems", "a plant, its dead"]),
        new("What did you last get way too competitive about?", false,
            ["a kids board game", "parking", "loading the dishwasher right", "Mini golf", "who gets the good chair"]),
        new("What do you always forget, no matter what?", false,
            ["why I walked in the room", "bags for the shop", "Bin day", "to reply after I read it", "umbrella, every time"]),
        new("What did you believe for far too long as a kid?", false,
            ["teachers sleep at school", "swallowed gum stays forever", "the moon was following our car", "Quicksand would come up more", "cats and dogs were married"]),
        new("What do you only do when nobody else is home?", false,
            ["eat standing at the counter", "sing the wrong words, loud", "Talk to the dog in full sentences", "leave every door open", "dinner straight from the pan"]),
        new("What small thing are you weirdly strict about?", false,
            ["how the towels get folded", "shoes off at the door", "crusts get eaten", "Nobody touches my charger", "the blinds have to be level"]),
        new("What do you keep buying even though you have enough?", false,
            ["pens", "mugs, theres no more space", "notebooks I never write in", "Hot sauce", "phone cables"]),
        new("What made you say \"never again\" and then you did it again?", false,
            ["staying up for one more episode", "all you can eat", "Cutting my own hair", "helping someone move", "spicy noodles"]),
        new("What would get you thrown out of a supermarket?", false,
            ["eating grapes before paying", "racing the carts", "Squeezing all the bread", "arguing with the machine", "napping in the garden section"]),
        new("What is the worst present you ever got?", false,
            ["one glove", "bathroom scales", "a book I gave them first", "Soap. just soap", "a calendar in march"]),
        new("What do you do to look busy?", false,
            ["carry some papers around", "type nothing very fast", "Sigh at my screen", "walk quickly", "open a spreadsheet"]),
        new("What easy thing are you secretly bad at?", false,
            ["telling left from right", "whistling", "Wrapping presents", "clapping in time", "opening those plastic bags"]),
        new("What food have you given up trying to cook?", false,
            ["rice, somehow", "poached eggs", "Pancakes, they never flip", "anything with yeast", "gravy"]),
        new("What useless thing do you know by heart?", false,
            ["an ad from years ago", "the alphabet backwards", "Every word of a song I hate", "pi, four digits of it", "the menu of a place that closed"]),
        new("What do you quietly judge people for?", false,
            ["wet spoon in the sugar", "Socks in bed", "talking on speaker", "milk before cereal", "never pushing their chair in"]),
    ];

    private static readonly Prompt[] Mature =
    [
        new("What harmless thing makes you irrationally pissed off?", true,
            ["people who dont put the cart back", "a lid not screwed on", "reply all emails", "the printer refusing to work", "one sock missing, every wash"]),
        new("What is your most embarrassing lazy-ass habit?", true,
            ["eating cereal straight from the box", "leaving laundry in the dryer", "rewatching the same show", "calling toast dinner", "ignoring my alarm"]),
        new("What is a ridiculous thing you would ban if you had the power?", true,
            ["leaf blowers before ten", "voice notes longer than a minute", "tiny restaurant portions", "surprise group photos", "monday mornings"]),
        new("What is the most pointless thing you have rage-quit?", true,
            ["a board game against my family", "assembling flat pack furniture", "a crossword", "a phone game level", "untangling headphones"]),
        new("What overhyped trend is honestly a load of crap?", true,
            ["fancy water bottles", "gender reveal parties", "influencer restaurants", "ten step skincare", "waking up at 5am"]),
        new("What is the dumbest hill you have chosen to die on?", true,
            ["how to hang the damn toilet roll", "ketchup stays out of the fridge", "no shoes in my house", "window seat owns the blind", "Cereal is soup"]),
    ];

    /// <summary>Every built-in prompt with its answers, for tests.</summary>
    internal static IReadOnlyList<Prompt> All { get; } = [.. Family, .. Mature];

    /// <summary>
    /// For a prompt nobody wrote answers for (every one the AI host writes): what a person types who has nothing. An answer
    /// that fits any prompt ("depends on my mood") reads as a dodge next to real ones.
    /// </summary>
    private static readonly string[] GenericAnswers =
    [
        "idk", "my mind went blank", "cant think of one rn", "pass lol", "had one and forgot it", "ran out of time",
        "nothing comes to mind", "I got nothing", "blank, sorry", "still thinking", "ask me later", "no clue honestly",
    ];

    /// <summary>Whether there are hand-written answers to <paramref name="prompt"/>, so that a scripted card really answers it.</summary>
    public static bool Knows(string prompt) => Family.Concat(Mature).Any(p => p.Text == prompt);

    /// <summary>Every built-in prompt that suits the room, in a random order.</summary>
    public static string[] Shuffled(ContentPolicy policy, IRandomSource? random = null) =>
        (random ?? CryptoRandomSource.Instance).Shuffled((policy.FamilyFriendly ? Family : [.. Family, .. Mature]).Select(p => p.Text));

    /// <summary>
    /// Why a written prompt cannot be used, or null when it can: empty, too long, or asking for something that would tell
    /// the room who someone is.
    /// </summary>
    public static string? Problem(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "empty"
        : text.Length > MaxLength ? $"{text.Length} chars (max {MaxLength})"
        : TextChecks.AsksForPersonalDetail(text) ? "asks for a personal detail"
        : null;

    /// <summary>
    /// A hand-written answer to <paramref name="prompt"/> in the bot's own voice, about as long as the room's
    /// (<paramref name="roomAnswers"/>) and not a copy of one, nor of an AI's card the room has already seen (<paramref name="shown"/>), when that
    /// can be helped. Always gives something.
    /// </summary>
    public static string ScriptedAnswer(string prompt, IReadOnlyList<string> roomAnswers, Guid botId, IRandomSource? random = null,
        IReadOnlyList<string>? shown = null)
    {
        random ??= CryptoRandomSource.Instance;
        string[] pool = Family.Concat(Mature).FirstOrDefault(p => p.Text == prompt)?.Answers ?? GenericAnswers;
        string[] taken = [.. roomAnswers, .. shown ?? []];
        string[] fresh = pool.Where(p => !NearCopy.IsNearCopy(p, taken)).ToArray();
        if (fresh.Length > 0) pool = fresh;

        // About as long as the room wrote: of two random picks, keep the one closer to the typical length.
        int typical = StyleProfile.Typical(roomAnswers.Select(t => t.Length));
        BotVoice voice = BotVoice.For(botId, StyleProfile.From(roomAnswers));
        string result = "";
        for (int attempt = 0; attempt < 6; attempt++)
        {
            string answer = random.Pick(pool);
            if (typical > 0)
            {
                string other = random.Pick(pool);
                if (Math.Abs(other.Length - typical) < Math.Abs(answer.Length - typical)) answer = other;
            }

            // Checked again once typed in the bot's voice, which may have changed a word or two.
            result = voice.Apply(answer, random, chat: false);
            if (!NearCopy.IsNearCopy(result, taken)) break;
        }
        return result;
    }
}
