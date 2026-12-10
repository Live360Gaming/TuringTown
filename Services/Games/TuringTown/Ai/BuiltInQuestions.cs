using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Services.Ai;

/// <summary>
/// The built-in onboarding questions: opinions, never trivia. The offline form (<see cref="BuiltInQuestionGenerator"/>),
/// the engine's replacements when a generated form fails its checks, and the scripted bots' answers to them.
/// </summary>
public static class BuiltInQuestions
{
    /// <summary>A free-text question with answers a person might give, in mixed lengths and moods.</summary>
    private sealed record TextTemplate(string Text, bool Mature, string[] Answers);

    private static readonly TextTemplate[] FamilyText =
    [
        new("What is the most overrated food, and why?", false,
            ["avocado toast, its just mushy bread", "Sushi. there I said it", "pumpkin spice everything", "kale", "Brunch. its breakfast but expensive", "cupcakes, way too much frosting"]),
        new("What is a hot take you will defend forever?", false,
            ["cold pizza beats hot pizza", "Cats are better than dogs", "socks with sandals are comfy", "winter is the best season", "breakfast for dinner is elite", "movies are way too long now"]),
        new("What do you think is the best way to spend a rainy day?", false,
            ["blanket, snacks and a movie", "Sleeping. obviously", "baking something and eating all of it", "puzzles and music", "video games all day", "staring out the window like im in a music video"]),
        new("What is something everyone loves that you just do not get?", false,
            ["camping. why sleep on the ground", "Coffee, tastes like burnt water", "theme parks, too many lines", "the beach, sand gets everywhere", "superhero movies", "escape rooms"]),
        new("What do you think makes a perfect sandwich?", false,
            ["crunchy bread and too much cheese", "Toasted. always toasted", "pickles, no debate", "pb and j, keep it simple", "the sauce honestly", "someone else making it"]),
        new("Which chore is secretly the worst, and why?", false,
            ["folding laundry, it never ends", "Dishes because of the soggy food bits", "vacuuming the stairs", "putting clothes away. I just wont", "emptying the dishwasher for some reason"]),
        new("What is a small thing that instantly ruins your mood?", false,
            ["stubbing my toe", "When the wifi drops", "wet socks", "forgetting my headphones", "slow walkers", "a song getting cut off"]),
        new("What do you think is the most useless invention?", false,
            ["self checkout lol", "Those tiny drink umbrellas", "smart fridges", "auto play videos", "selfie sticks", "white sneakers"]),
        new("What is a snack combo that sounds weird but is actually great?", false,
            ["fries dipped in a milkshake", "Apples and peanut butter", "popcorn with chocolate chips", "pickles and chips", "cheese on apple pie", "pretzels in ice cream"]),
        new("What would you do with a completely free Saturday?", false,
            ["sleep in and then nap", "Long walk and a big breakfast", "binge a whole season", "clean everything then do nothing", "go to the library", "road trip somewhere random"]),
        new("What is a skill you wish you could learn instantly?", false,
            ["playing piano", "Speaking every language", "cooking without a recipe", "drawing", "juggling honestly", "fixing my own car"]),
        new("What is the best smell in the world?", false,
            ["fresh bread", "Rain on hot pavement", "coffee in the morning", "a new book", "cookies baking", "laundry out of the dryer"]),
        new("Which fictional place would you want to live in?", false,
            ["somewhere with dragons but safe", "A cozy village from a cartoon", "anywhere with talking animals", "a giant candy land", "a space station", "a treehouse city"]),
        new("What is something you were weirdly proud of as a kid?", false,
            ["my rock collection", "Tying my shoes first in class", "a perfect spelling test", "my bike skills", "staying up til midnight once", "my sticker book"]),
    ];

    private static readonly TextTemplate[] MatureText =
    [
        new("What harmless thing makes you irrationally pissed off?", true,
            ["people who dont put the cart back", "slow walkers", "reply all emails", "the printer refusing to work", "wet socks"]),
        new("What is your most embarrassing lazy-ass habit?", true,
            ["eating cereal straight from the box", "leaving laundry in the dryer", "rewatching the same show", "calling toast dinner", "ignoring my alarm"]),
        new("What petty thing would you put in a swear jar?", true,
            ["meetings that could be emails", "people spoiling the ending", "loud chewing", "slow internet", "the snooze button"]),
        new("What is a ridiculous thing you would ban if you had the power?", true,
            ["reply all emails", "voice notes longer than a minute", "tiny restaurant portions", "slow walkers", "monday mornings"]),
        new("What is the most pointless thing you have rage-quit?", true,
            ["a board game against my family", "assembling flat pack furniture", "a crossword", "a phone game level", "untangling headphones"]),
        new("What overhyped trend is honestly a load of crap?", true,
            ["fancy water bottles", "gender reveal parties", "influencer restaurants", "ten step skincare", "waking up at 5am"]),
    ];

    /// <summary>For a question the bot has no list for (a generated one): opinion-shaped, so it fits most questions.</summary>
    internal static readonly string[] GenericAnswers =
    [
        "honestly depends on my mood", "I go back and forth on this", "probably the obvious one", "cant pick just one",
        "the simple option every time", "something cozy", "Whatever is the least effort lol", "no strong feelings tbh",
        "I would overthink this way too much", "the weird option, always", "anything but the popular answer",
    ];

    private sealed record ChoiceTemplate(string Text, bool Mature, string[] Options, int MaxSelect);

    /// <summary>An era question: each option with the decade it is typical of (see <see cref="Eras"/>).</summary>
    private sealed record EraTemplate(string Text, (string Option, string Era)[] Options);

    // What people grew up with, never their age. All family friendly, so they suit every room.
    private static readonly EraTemplate[] EraPool =
    [
        new("Which game console takes you back?", [("NES", "1980s"), ("PlayStation", "1990s"), ("Wii", "2000s"), ("Nintendo Switch", "2010s")]),
        new("Which cartoon did you grow up with?", [("The Smurfs", "1980s"), ("Rugrats", "1990s"), ("SpongeBob", "2000s"), ("Adventure Time", "2010s"), ("Bluey", "2020s")]),
        new("How did you first listen to music?", [("Cassette tapes", "1980s"), ("CDs", "1990s"), ("An iPod", "2000s"), ("Streaming", "2010s")]),
        new("Which toy craze do you remember best?", [("Cabbage Patch Kids", "1980s"), ("Tamagotchi", "1990s"), ("Webkinz", "2000s"), ("Fidget spinners", "2010s"), ("Squishmallows", "2020s")]),
        new("Which movie night pick feels like childhood?", [("E.T.", "1980s"), ("The Lion King", "1990s"), ("Shrek", "2000s"), ("Frozen", "2010s"), ("Encanto", "2020s")]),
        new("Which dance craze do you remember?", [("The Moonwalk", "1980s"), ("The Macarena", "1990s"), ("The Cha Cha Slide", "2000s"), ("Gangnam Style", "2010s")]),
    ];

    private static readonly ChoiceTemplate[] FamilySingle =
    [
        new("Is a hot dog a sandwich?", false, ["Yes", "No", "Only on weekends", "It is a taco"], 1),
        new("Pineapple on pizza is...", false, ["A crime", "Genius", "Fine I guess", "Never tried it"], 1),
        new("When is breakfast food best?", false, ["Morning only", "Any time", "Midnight", "Dinner"], 1),
        new("Cereal first or milk first?", false, ["Cereal first", "Milk first", "No milk at all", "Who even cares"], 1),
        new("The best season is...", false, ["Summer", "Autumn", "Winter", "Spring"], 1),
        new("Socks with sandals?", false, ["Never", "Comfy so yes", "Only at home", "Fashion icon"], 1),
        new("The best pet is...", false, ["Dog", "Cat", "Fish", "Something weird like a lizard"], 1),
        new("Beach or mountains?", false, ["Beach", "Mountains", "Neither, stay home", "Both in one trip"], 1),
        new("Early bird or night owl?", false, ["Early bird", "Night owl", "Tired all day", "Depends on snacks"], 1),
        new("How do you eat a cookie?", false, ["In one bite", "Nibble the edges", "Dunk it", "Crumble it on ice cream"], 1),
        new("The best way to travel is...", false, ["Plane", "Train", "Road trip", "Teleport please"], 1),
        new("Pancakes or waffles?", false, ["Pancakes", "Waffles", "French toast", "Cereal is fine"], 1),
        new("If you could have one superpower?", false, ["Flying", "Invisibility", "Super speed", "Talking to animals", "Never needing sleep"], 1),
    ];

    private static readonly ChoiceTemplate[] MatureSingle =
    [
        new("Which petty annoyance deserves a swear jar?", true, ["Reply-all emails", "Loud chewing", "Spoilers", "Slow walkers"], 1),
        new("Your lazy-ass dinner of choice?", true, ["Cereal", "Cold pizza", "Toast", "Leftovers"], 1),
        new("Which damn noise annoys you most?", true, ["Car alarms", "Loud chewing", "Pen clicking", "Leaf blowers"], 1),
        new("Worst crap to step on barefoot?", true, ["A toy brick", "Something wet", "A cereal flake", "A cat toy"], 1),
    ];

    private static readonly ChoiceTemplate[] FamilyMulti =
    [
        new("Which of these are overrated? Pick up to 3.", false, ["Brunch", "Camping", "Theme parks", "Avocado toast", "Road trips", "Fancy coffee"], 3),
        new("Which of these are secretly great? Pick up to 3.", false, ["Cold pizza", "Rainy days", "Board games", "Naps", "Grocery shopping", "Early mornings"], 3),
        new("Which snacks belong at movie night? Pick up to 3.", false, ["Popcorn", "Nachos", "Candy", "Pizza", "Ice cream"], 3),
        new("Which pizza toppings are the best? Pick up to 3.", false, ["Pepperoni", "Mushrooms", "Pineapple", "Extra cheese", "Olives", "Peppers"], 3),
        new("Which would you bring to a desert island? Pick up to 2.", false, ["A good book", "Sunscreen", "A hammock", "Snacks", "A guitar", "A best friend"], 2),
        new("Which chores do you not mind doing? Pick up to 3.", false, ["Dishes", "Laundry", "Vacuuming", "Cooking", "Yard work", "Grocery runs"], 3),
        new("Which of these are perfect on a lazy Sunday? Pick up to 3.", false, ["Pancakes", "Naps", "Long walks", "Puzzles", "Movies", "Video games"], 3),
        new("Which animals would make the best roommates? Pick up to 2.", false, ["Penguin", "Golden retriever", "Sloth", "Owl", "Raccoon", "Cat"], 2),
        new("Which dessert would you never turn down? Pick up to 3.", false, ["Ice cream", "Brownies", "Cheesecake", "Cookies", "Apple pie", "Donuts"], 3),
        new("Which classes did you actually enjoy as a kid? Pick up to 3.", false, ["Math", "Art", "Science", "History", "Music", "Gym"], 3),
        new("Which holidays are the most fun? Pick up to 3.", false, ["Halloween", "New Year", "Birthdays", "Summer break", "Thanksgiving", "Winter holidays"], 3),
        new("Which sounds are the most relaxing? Pick up to 3.", false, ["Rain", "Ocean waves", "A crackling fire", "Birds", "Wind chimes", "A cat purring"], 3),
        new("Which superpowers would be most useful? Pick up to 2.", false, ["Flying", "Teleporting", "Mind reading", "Super strength", "Freezing time", "Healing"], 2),
    ];

    private static readonly ChoiceTemplate[] MatureMulti =
    [
        new("Which petty things piss you off? Pick up to 3.", true, ["Loud chewing", "Spoilers", "Slow walkers", "Reply-all emails", "Wet socks"], 3),
        new("Which lazy-ass choices do you defend? Pick up to 3.", true, ["Cereal for dinner", "Cold pizza", "Ignoring chores", "Midnight snacks", "Snoozing alarms"], 3),
        new("Which damn things ruin a road trip? Pick up to 3.", true, ["Traffic", "No snacks", "Bad music", "Wrong turns", "Car sickness", "Backseat drivers"], 3),
        new("Which crappy jobs would you hate most? Pick up to 2.", true, ["Cleaning gutters", "Telemarketing", "Mall Santa", "Dog walking in rain", "Toll booth", "Theme park mascot"], 2),
        new("Which petty crimes against food piss you off? Pick up to 3.", true, ["Soggy fries", "Cold coffee", "Burnt toast", "Too much ice", "Stale chips", "Tiny portions"], 3),
    ];

    /// <summary>
    /// Used by <see cref="BuiltInQuestionGenerator"/>, and directly by the engine when a generator returns questions
    /// that fail validation. Hand-written opinion questions of every kind, picked at random, in a random order.
    /// </summary>
    public static IReadOnlyList<OnboardingQuestion> Form(ContentPolicy policy, QuestionMix mix, IRandomSource? random = null)
    {
        random ??= CryptoRandomSource.Instance;
        List<OnboardingQuestion> picked = [];

        TextTemplate[] textPool = policy.FamilyFriendly ? FamilyText : [.. FamilyText, .. MatureText];
        foreach (TextTemplate t in Draw(textPool, mix.Text, random))
            picked.Add(new OnboardingQuestion("", QuestionKind.Text, t.Text, t.Mature, [], 0, 0));

        ChoiceTemplate[] singles = policy.FamilyFriendly ? FamilySingle : [.. FamilySingle, .. MatureSingle];
        foreach (ChoiceTemplate t in Draw(singles, mix.SingleChoice, random))
            picked.Add(ToQuestion(t, QuestionKind.SingleChoice, random));

        ChoiceTemplate[] multis = policy.FamilyFriendly ? FamilyMulti : [.. FamilyMulti, .. MatureMulti];
        foreach (ChoiceTemplate t in Draw(multis, mix.MultiChoice, random))
            picked.Add(ToQuestion(t, QuestionKind.MultiChoice, random));

        // A mature room gets one mature question; never in place of an era question, which keeps the mix.
        int[] swappable = picked.Select((q, i) => (q, i)).Where(x => !x.q.IsEra).Select(x => x.i).ToArray();
        if (!policy.FamilyFriendly && swappable.Length > 0 && !picked.Any(q => q.Mature))
        {
            int index = random.Pick(swappable);
            picked[index] = MatureQuestion(picked[index].Kind, random);
        }

        foreach (EraTemplate t in Draw(EraPool, mix.Era, random))
            picked.Add(ToEraQuestion(t, random));

        return random.Shuffled(picked)
            .Select((q, i) => q with { Id = $"q{i + 1}" })
            .ToArray();
    }

    internal static OnboardingQuestion MatureQuestion(QuestionKind kind, IRandomSource random) => kind switch
    {
        QuestionKind.Text => TextQuestion(random.Pick(MatureText)),
        QuestionKind.SingleChoice => ToQuestion(random.Pick(MatureSingle), kind, random),
        QuestionKind.MultiChoice => ToQuestion(random.Pick(MatureMulti), kind, random),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static OnboardingQuestion TextQuestion(TextTemplate t) =>
        new("", QuestionKind.Text, t.Text, t.Mature, [], 0, 0);

    internal static IReadOnlyList<OnboardingQuestion> QuestionCandidates(ContentPolicy policy, QuestionKind kind, bool matureOnly = false,
        IRandomSource? random = null)
    {
        random ??= CryptoRandomSource.Instance;
        IEnumerable<OnboardingQuestion> questions = kind switch
        {
            QuestionKind.Text => FamilyText.Concat(MatureText).Select(TextQuestion),
            QuestionKind.SingleChoice => FamilySingle.Concat(MatureSingle).Select(t => ToQuestion(t, kind, random)),
            QuestionKind.MultiChoice => FamilyMulti.Concat(MatureMulti).Select(t => ToQuestion(t, kind, random)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return random.Shuffled(questions.Where(q => (!policy.FamilyFriendly || !q.Mature) && (!matureOnly || q.Mature)));
    }

    /// <summary>The built-in era questions, in a random order, for the engine's fallback form.</summary>
    internal static IReadOnlyList<OnboardingQuestion> EraCandidates(IRandomSource? random = null)
    {
        random ??= CryptoRandomSource.Instance;
        return random.Shuffled(EraPool.Select(t => ToEraQuestion(t, random)));
    }

    private static OnboardingQuestion ToEraQuestion(EraTemplate t, IRandomSource random)
    {
        QuestionOption[] options = random.Shuffled(t.Options)
            .Select((o, i) => new QuestionOption(((char)('a' + i)).ToString(), o.Option, false, o.Era))
            .ToArray();
        return new OnboardingQuestion("", QuestionKind.SingleChoice, t.Text, false, options, 1, 1);
    }

    private static OnboardingQuestion ToQuestion(ChoiceTemplate t, QuestionKind kind, IRandomSource random)
    {
        QuestionOption[] options = random.Shuffled(t.Options)
            .Select((text, i) => new QuestionOption(((char)('a' + i)).ToString(), text, false))
            .ToArray();
        return new OnboardingQuestion("", kind, t.Text, t.Mature, options, 1, kind == QuestionKind.SingleChoice ? 1 : Math.Min(t.MaxSelect, options.Length));
    }

    /// <summary>
    /// Takes <paramref name="count"/> distinct items at random, starting over with a fresh shuffle if the pool is
    /// smaller than the count (a game configured with more questions than there are built in).
    /// </summary>
    private static List<T> Draw<T>(T[] pool, int count, IRandomSource random)
    {
        List<T> result = [];
        while (result.Count < count && pool.Length > 0)
            result.AddRange(random.Shuffled(pool).Take(count - result.Count));
        return result;
    }

    /// <summary>The answers a person might give to a built-in free-text question, or null for any other question.</summary>
    internal static string[]? TextAnswers(string question) =>
        FamilyText.Concat(MatureText).FirstOrDefault(t => t.Text == question)?.Answers;

}
