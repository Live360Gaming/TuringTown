using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Tests;

/// <summary>The show host on a fake model: what it asks for, and what it keeps of the reply.</summary>
public class FoundryShowHostTests
{
    private static FoundryShowHost Host(FakeLlmClient llm) => new(llm, new BotPrompts(), AiKit.Options());

    [Fact]
    public async Task The_run_sheet_is_read_from_the_reply_and_a_line_that_gives_the_AI_away_is_dropped()
    {
        string beat = ShowBeats.All[0], other = ShowBeats.All[1];
        FakeLlmClient llm = new()
        {
            Reply = _ => $$$"""
                {"questions":["What would you cook for a crowd?"],"topic":"Pineapple on pizza",
                 "lines":{"{{{beat}}}":"Grab your phones, it is time!","{{{other}}}":"As an AI language model, I cannot do that."}}
                """
        };

        RunSheet sheet = await Host(llm).PlanAsync(new ShowRequest(AiKit.Family), default);

        Assert.Equal(["What would you cook for a crowd?"], sheet.Questions);
        Assert.Equal("Pineapple on pizza", sheet.Topic);
        Assert.Equal("Grab your phones, it is time!", sheet.Lines[beat]);
        Assert.False(sheet.Lines.ContainsKey(other));
        LlmCall call = Assert.Single(llm.Of("Show"));
        Assert.Equal("run_sheet", call.Schema!.Name);
    }

    [Fact]
    public async Task The_hot_topic_is_read_from_the_reply_and_an_empty_one_keeps_the_run_sheet_s()
    {
        FakeLlmClient llm = new() { Reply = _ => """{"topic":"Who really ate the last slice?"}""" };
        TopicRequest request = new(AiKit.Family, [new ChatLine("Blue Kiwi", "pizza")]);

        Assert.Equal("Who really ate the last slice?", await Host(llm).TopicAsync(request, default));

        llm.Reply = _ => """{"topic":"   "}""";
        Assert.Null(await Host(llm).TopicAsync(request, default));
    }
}
