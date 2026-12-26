using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>The bots' typing slips: how often, in what, and what they must never touch or turn a word into.</summary>
public class BotTypingTests
{
    private static readonly IRandomSource Dice = CryptoRandomSource.Instance;
    private static readonly StyleProfile Casual = new(15, 0.8, 0.01, 0);
    private static readonly StyleProfile Neat = new(25, 0, 0.05, 0);

    private static BotKey Bot(bool dropsApostrophes = false)
    {
        byte[] id = Guid.NewGuid().ToByteArray();
        id[4] = (byte)(dropsApostrophes ? id[4] & ~1 : id[4] | 1);
        return new BotKey(Guid.NewGuid(), new Guid(id));
    }

    private static string[] Slips(string text, int max = 200, string[]? keep = null, bool keepEnding = false) =>
        Enumerable.Range(0, 1500).Select(_ => BotTyping.Slip(text, max, Dice, keep, keepEnding)).Distinct().ToArray();

    [Fact]
    public void OffMeansOff()
    {
        for (int i = 0; i < 200; i++)
            Assert.Equal("i don't think your pineapple counts", BotTyping.Type("i don't think your pineapple counts", Bot(true), Casual, 0, 200, Dice));
    }

    [Fact]
    public void MostMessagesHaveNoSlip_AndANeatRoomGetsHalfAsMany()
    {
        double Share(StyleProfile room) => Enumerable.Range(0, 20000)
            .Count(_ => BotTyping.Type("probably pineapple pizza forever", Bot(), room, 12, 200, Dice) != "probably pineapple pizza forever") / 20000.0;

        Assert.InRange(Share(Casual), 0.10, 0.14);
        Assert.InRange(Share(Neat), 0.045, 0.075);
    }

    [Fact]
    public void ApostrophesAreDroppedAlways_OnlyByABotWithTheHabit_InACasualRoom()
    {
        const string line = "i don't think that\u2019s it";
        Assert.Equal("i dont think thats it", BotTyping.Type(line, Bot(true), Casual, 0.0001, 200, Dice));
        Assert.Equal(line, BotTyping.Type(line, Bot(false), Casual, 0.0001, 200, Dice));
        Assert.Equal(line, BotTyping.Type(line, Bot(true), Neat, 0.0001, 200, Dice));
        Assert.Equal(line, BotTyping.Type(line, Bot(true), StyleProfile.Empty, 0.0001, 200, Dice));
    }

    [Fact]
    public void EveryKindOfSlipHappens()
    {
        string[] slips = Slips("i don't like your sandwich");
        Assert.Contains("i dont like your sandwich", slips);
        Assert.Contains("i don't like you're sandwich", slips);
        Assert.Contains("i don't like your sandwihc", slips);
        Assert.Contains("i don't like your sandwch", slips);
        Assert.DoesNotContain(slips, s => s.StartsWith("i dont like you're", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("@Purple Mango wrote number 1234")]
    [InlineData("NASA, KFC and IKEA")]
    [InlineData("we met Beyonce at Costco")]
    [InlineData("no idk")]
    [InlineData("")]
    public void NamesNumbersAndShortWordsStay(string text) =>
        // "wrote" and "number" may slip in the first line; nothing else may.
        Assert.All(Slips(text, keep: ["Purple Mango"]), s =>
        {
            foreach (string kept in new[] { "@Purple Mango", "1234", "NASA", "KFC", "IKEA", "Beyonce", "Costco", "idk" }.Where(text.Contains))
                Assert.Contains(kept, s);
        });

    [Fact]
    public void AnAliasIsKeptWithoutItsAtSignToo() =>
        Assert.Equal(["purple mango"], Slips("purple mango", keep: ["Purple Mango"]));

    [Fact]
    public void ThePunchlineAndTheFirstLetterStay() =>
        Assert.All(Slips("another haunted trampoline", keepEnding: true), s =>
        {
            Assert.EndsWith(" trampoline", s);
            Assert.StartsWith("a", s);
            Assert.Contains(" h", s);
        });

    [Fact]
    public void ASlipNeverMakesARudeWord_OrALongerMessageThanAllowed()
    {
        const string text = "count that shirt, birch, sheet, clock, duck, ducks, grape, grapes, title, titles, pinch, shift, shirts, counts, clocks";
        string[] rude = ["cunt", "shit", "bitch", "cock", "dick", "rape", "tits", "fuck"];
        string[] slips = Slips(text, text.Length);
        Assert.True(slips.Length > 20);
        Assert.All(slips, s =>
        {
            Assert.True(s.Length <= text.Length);
            Assert.All(rude, r => Assert.True(Count(s, r) <= Count(text, r), $"{r} in {s}"));
        });

        static int Count(string s, string word) => s.Split(word).Length - 1;
    }

    [Fact]
    public async Task ABotsCardGetsASlip_ButStillCannotTwinAHumans()
    {
        // Every card slips. The bot first writes what a human wrote: a typo must not carry it past the copy check.
        Harness h = new(humans: 2, o => o.BotCardTypoPercent = 1000);
        h.Agent.Answer = r => r.Refused.Count == 0 ? "pineapple sandwich" : "enormous strawberry pancakes";
        await h.StartAsync();
        await h.WriteAsync(i => i == 0 ? "pineapple sandwich" : "rain on the roof");
        await h.ToAsync(TuringTownStages.Lineup, 1);

        string bot = h.Lineup.Cards.Single(c => c.Id == h.AiCards[0]).Text;
        Assert.NotEqual("enormous strawberry pancakes", bot);
        Assert.InRange(bot.Length, 27, 29);
        Assert.Equal(["pineapple sandwich"], h.Agent.AnswerRequests[1].Refused);
    }
}
