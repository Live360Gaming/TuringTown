using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// The contract types the game-independence plan builds on (phase B). Nothing uses them yet; these pin what later
/// phases rely on: each game declares exactly the stages it sends, an actor cannot be made up, and night facts are
/// well formed.
/// </summary>
public sealed class ContractTypeTests
{
    // The hub's JSON settings (Program.cs): camelCase, enums as strings.
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void Each_stage_is_declared_once_by_its_game_and_matches_the_wire()
    {
        // The stages each game sends (the wire baseline), and the night's own.
        Dictionary<string, string[]> wire = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baselines", "stages.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split(' '))
            .GroupBy(p => p[0], p => p[1])
            .ToDictionary(g => g.Key, g => g.Distinct().Order().ToArray());

        Assert.Equal(wire["game-night"], Declared(typeof(NightStages)));
        Assert.Equal(wire["turing-town"], Declared(typeof(TuringTownStages)));
        Assert.Equal(wire["witty-bits"], Declared(typeof(WittyBitsStages)));
        Assert.Equal(wire["shout-out"], Declared(typeof(ShoutOutStages)));
    }

    /// <summary>The stage names a stages class declares; each constant's value is its own name.</summary>
    private static string[] Declared(Type stages) =>
        stages.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f =>
            {
                string value = f.GetRawConstantValue() is { } raw && f.FieldType.IsEnum ? Enum.GetName(f.FieldType, raw)! : (string)f.GetValue(null)!;
                Assert.Equal(f.Name, value);
                return value;
            })
            .Order()
            .ToArray();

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
    public void A_night_keeps_the_last_write_of_a_replace_fact_and_a_bounded_history_of_an_append_fact()
    {
        NightContext night = new();
        Assert.False(night.TryGet(NightFacts.RoomEras, out _));
        Assert.Empty(night.GetOrDefault(NightFacts.RoomEras, []));

        night.Set(NightFacts.RoomEras, [new EraCount("1990s", 2)]);
        night.Set(NightFacts.RoomEras, [new EraCount("2000s", 3)]);
        Assert.True(night.TryGet(NightFacts.RoomEras, out IReadOnlyList<EraCount>? eras));
        Assert.Equal([new EraCount("2000s", 3)], eras);

        NightFact<int> counts = NightFact<int>.Append("counts", FactPrivacy.ServerOnly, 3);
        for (int i = 1; i <= 5; i++) night.Add(counts, i);
        Assert.Equal([3, 4, 5], night.Items(counts));

        // A fact is written only by its merge rule.
        Assert.Throws<InvalidOperationException>(() => night.Add(NightFact<int>.Replace("one", FactPrivacy.ServerOnly), 1));
        Assert.Throws<InvalidOperationException>(() => night.Set(counts, 1));
    }

    [Fact]
    public void Only_team_context_facts_reach_the_bots()
    {
        NightContext night = new();
        night.Set(NightFacts.RoomEras, [new EraCount("1980s", 4)]);
        night.AddHighlight("Everyone laughed at the cat answer.");

        string snapshot = JsonSerializer.Serialize(night.Snapshot());
        Assert.Contains("cat answer", snapshot);
        Assert.DoesNotContain("1980s", snapshot);
    }

    [Fact]
    public void A_game_result_awards_seats_or_sides()
    {
        Guid seat = Guid.NewGuid();
        GameResult result = new(true, [new Award(new AwardRecipient.Seat(seat), 300, "closest"), new Award(new AwardRecipient.Team(Side.Ai), 1000, "won")], []);

        Assert.Equal([new AwardRecipient.Seat(seat), new AwardRecipient.Team(Side.Ai)], result.Awards.Select(a => a.Recipient));
        Assert.False(GameResult.Failed.Completed);
        Assert.Equal(new Dictionary<Guid, int> { [seat] = 300 }, result.SeatPoints());
    }
}
