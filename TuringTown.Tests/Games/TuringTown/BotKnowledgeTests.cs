using System.Text.Json;
using System.Text.Json.Serialization;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// The knowledge rule: a bot knows it is a bot, the rules, its own cards and the room's public information, and nothing
/// about which other player is human or bot (not even its teammate), nor who wrote any card but its own.
/// </summary>
public class BotKnowledgeTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// A request must carry no role and no author. The only thing that may say "AI" is a card of a finished round, which the
    /// Reveal showed everyone.
    /// </summary>
    private static void AssertKnowsNothing(string requestJson)
    {
        void Walk(JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        string name = property.Name.ToLowerInvariant();
                        Assert.NotEqual("isbot", name);
                        foreach (string word in new[] { "role", "teammate", "author", "playerid" }) Assert.DoesNotContain(word, name);
                        if (name == "wasai") Assert.Contains("history", path, StringComparison.OrdinalIgnoreCase);
                        Walk(property.Value, $"{path}.{property.Name}");
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray()) Walk(item, path + "[]");
                    break;
            }
        }

        using JsonDocument doc = JsonDocument.Parse(requestJson);
        Walk(doc.RootElement, "");
    }

    private static string[] AllRequests(Harness h)
    {
        List<string> sent = [];
        lock (h.Agent.AnswerRequests) sent.AddRange(h.Agent.AnswerRequests.Select(r => JsonSerializer.Serialize(r, Json)));
        lock (h.Agent.ChatRequests) sent.AddRange(h.Agent.ChatRequests.Select(r => JsonSerializer.Serialize(r, Json)));
        return sent.ToArray();
    }

    [Fact]
    public async Task No_request_to_a_bot_carries_a_role_or_an_author()
    {
        Harness h = new(humans: 5, o => o.BotMessagesPerRound = 2);
        await h.ToLineupAsync(2, h.SpotAsync);
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Context.Round == 2); }, "a chat turn in round 2");

        string[] sent = AllRequests(h);
        Assert.NotEmpty(sent);
        Assert.All(sent, AssertKnowsNothing);
        // No seat's id either, except the bot's own (its key).
        Assert.All(h.Humans, p => Assert.All(sent, r => Assert.DoesNotContain(p.Id.ToString(), r)));

        // The other players are bare aliases, humans and the other bot alike.
        lock (h.Agent.ChatRequests)
            Assert.All(h.Agent.ChatRequests, chat => Assert.Equal(
                h.Room.GetSeats().Where(s => s.Alias != chat.Context.BotAlias).Select(s => s.Alias).Order(), chat.Context.OtherPlayers.Order()));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task A_bot_gets_its_own_key_alias_and_card(int humans)
    {
        Harness h = new(humans, o => { o.BotMessagesPerRound = 1; o.TwoAiRoundPercent = 100; });
        // Short, so that two aliases with a word in common are not near copies of each other.
        h.Agent.Answer = r => $"{r.Context.BotAlias} marker";
        await h.ToLineupAsync();
        PlayerSeat[] bots = h.Room.GetSeats().Where(s => s.IsBot).ToArray();
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Select(r => r.Context.BotAlias).Distinct().Count() == bots.Length; }, "every bot's chat turn");

        ChatRequest[] requests;
        lock (h.Agent.ChatRequests) requests = h.Agent.ChatRequests.ToArray();
        foreach (PlayerSeat bot in bots)
        {
            ChatRequest request = requests.First(r => r.Context.BotAlias == bot.Alias);
            Assert.Equal(new BotKey(h.Engine.GameId, bot.Id), request.Context.Key);
            Assert.DoesNotContain(bot.Alias, request.Context.OtherPlayers);
            Assert.Equal($"{bot.Alias} marker", Assert.Single(request.Context.OwnAnswers).Text);
            Assert.Equal($"{bot.Alias} marker", request.Cards.Single(c => c.Id == request.OwnCardId).Text);

            // The other bot's card is on the table like any other, and nothing in the context says whose it is.
            foreach (PlayerSeat other in bots.Where(b => b.Id != bot.Id))
                Assert.DoesNotContain($"{other.Alias} marker", JsonSerializer.Serialize(request.Context, Json));
        }
    }

    [Fact]
    public async Task A_bot_is_shown_the_finished_rounds_as_the_reveal_showed_them()
    {
        Harness h = new(humans: 3, o => o.BotMessagesPerRound = 1, bots: 1);
        await h.ToLineupAsync();
        await h.FrameAsync(h.Humans[0]);
        LineupRevealData reveal = await h.RevealAsync(1);
        await h.ToAsync(TuringTownStages.Writing, 2);
        await h.ToLineupAsync(2);
        await h.UntilAsync(() => { lock (h.Agent.ChatRequests) return h.Agent.ChatRequests.Any(r => r.Context.Round == 2); }, "a round 2 chat request");

        ChatRequest request;
        lock (h.Agent.ChatRequests) request = h.Agent.ChatRequests.First(r => r.Context.Round == 2);
        RoundOutcome outcome = Assert.Single(request.Context.History);
        Assert.Equal((1, reveal.Prompt), (outcome.Round, outcome.Prompt));
        Assert.Equal(reveal.Cards, outcome.Cards);
        Assert.Equal(2, request.Context.OwnAnswers.Count);
    }
}
