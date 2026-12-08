using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// The contract types the game-independence plan builds on (phase B). Nothing uses them yet; these pin what later
/// phases rely on: a <see cref="StageId"/> is the same JSON as the <see cref="Stage"/> enum, an actor cannot be made up,
/// and night facts are well formed.
/// </summary>
public sealed class ContractTypeTests
{
    // The hub's JSON settings (Program.cs): camelCase, enums as strings.
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void A_stage_id_is_the_same_json_as_the_stage_enum()
    {
        foreach (Stage stage in Enum.GetValues<Stage>())
        {
            StageId id = new(stage.ToString());
            Assert.Equal(JsonSerializer.Serialize(stage, Wire), JsonSerializer.Serialize(id, Wire));
            Assert.Equal(id, JsonSerializer.Deserialize<StageId>(JsonSerializer.Serialize(stage, Wire), Wire));
        }
    }

    [Fact]
    public void The_night_stages_are_the_night_members_of_the_stage_enum()
    {
        Assert.Equal(["Lobby", "Planning", "Scoreboard", "Finale"], NightStages.All.Select(s => s.Value));
        Assert.All(NightStages.All, s => Assert.True(Enum.IsDefined(Enum.Parse<Stage>(s.Value))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("results")]
    [InlineData("Hot Topic")]
    [InlineData("Hot-Topic")]
    [InlineData("1Up")]
    public void A_stage_id_is_one_pascal_case_word(string value)
    {
        Assert.Throws<ArgumentException>(() => new StageId(value));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StageId>(JsonSerializer.Serialize(value), Wire));
    }

    [Fact]
    public void A_default_stage_id_is_never_sent()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(StageId), Wire));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StageId>("null", Wire));
    }

    [Fact]
    public void An_act_request_reads_from_the_wire_and_never_names_an_actor()
    {
        ActRequest request = JsonSerializer.Deserialize<ActRequest>(
            """{"gameId":"shout-out","stageSeq":7,"action":"buzz","payload":{"optionId":"b"},"clientActionId":"x1"}""", Wire)!;

        Assert.Equal(("shout-out", 7L, "buzz", "x1"), (request.GameId, request.StageSeq, request.Action, request.ClientActionId));
        Assert.Equal("b", request.Payload.GetProperty("optionId").GetString());
        Assert.DoesNotContain(typeof(ActRequest).GetProperties(), p => p.Name.Contains("Player") || p.Name.Contains("Actor") || p.Name.Contains("Token"));
    }

    [Fact]
    public void An_act_result_says_why_with_a_stable_code()
    {
        Assert.Equal("""{"ok":true,"code":null,"message":null}""", JsonSerializer.Serialize(ActResult.Success, Wire));
        Assert.Equal("""{"ok":false,"code":"Stale","message":"That part is already over."}""",
            JsonSerializer.Serialize(ActResult.Fail(ActError.Stale, "That part is already over."), Wire));

        // The codes are part of the wire: new ones go at the end.
        Assert.Equal(
            ["NotJoined", "SeatTaken", "Forbidden", "NoGame", "WrongGame", "Stale", "NotNow", "Invalid", "Duplicate", "Cancelled", "Rejected"],
            Enum.GetNames<ActError>());
    }

    [Fact]
    public void Only_engine_code_can_make_a_bot_actor()
    {
        Guid seat = Guid.NewGuid();

        Assert.Equal((ActorKind.Bot, seat), (GameActor.Bot(seat).Kind, GameActor.Bot(seat).Seat));
        Assert.Equal((ActorKind.Player, seat), (GameActor.Player(seat).Kind, GameActor.Player(seat).Seat));
        Assert.Null(GameActor.Host.Seat);
        Assert.Throws<ArgumentException>(() => GameActor.Player(Guid.Empty));
        Assert.True(typeof(GameActor).GetMethod(nameof(GameActor.Bot), BindingFlags.NonPublic | BindingFlags.Static)!.IsAssembly);
        Assert.Empty(typeof(GameActor).GetConstructors());
    }

    [Fact]
    public void Night_facts_are_declared_with_unique_kebab_keys()
    {
        Assert.Equal(["room-eras", "highlights"], new object[] { NightFacts.RoomEras, NightFacts.Highlights }.Select(f => f.ToString()));
        Assert.Equal((FactPrivacy.ServerOnly, FactMerge.Replace), (NightFacts.RoomEras.Privacy, NightFacts.RoomEras.Merge));
        Assert.Equal((FactPrivacy.TeamContext, FactMerge.Append, NightContext.MaxHighlights),
            (NightFacts.Highlights.Privacy, NightFacts.Highlights.Merge, NightFacts.Highlights.MaxItems));

        Assert.Throws<ArgumentException>(() => NightFact<int>.Replace("Room Eras", FactPrivacy.ServerOnly));
        Assert.Throws<ArgumentOutOfRangeException>(() => NightFact<int>.Append("x", FactPrivacy.ServerOnly, 0));
    }

    [Fact]
    public void A_game_result_awards_seats_or_sides()
    {
        Guid seat = Guid.NewGuid();
        GameResult result = new(true, [], [new Award(new AwardRecipient.Seat(seat), 300, "closest"), new Award(new AwardRecipient.Team(Side.Ai), 1000, "won")], []);

        Assert.Equal([new AwardRecipient.Seat(seat), new AwardRecipient.Team(Side.Ai)], result.Awards.Select(a => a.Recipient));
        Assert.False(GameResult.Failed.Completed);
        Assert.Empty(result.SeatTags);
    }
}
