using System.Text.RegularExpressions;
using TuringTown.Hubs;

namespace TuringTown.Tests;

/// <summary>
/// The client stops reconnecting only on the hub's exact "gone for good" join refusals. If the server's wording and the
/// client's list drift apart, a closed room turns into an endless reconnect loop, so the two are checked together here.
/// </summary>
public class JoinRefusalTests
{
    private static string ClientFile()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TuringTown.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "game", "src", "core", "gameHub.js");
    }

    [Fact]
    public void The_client_knows_every_final_join_refusal_and_no_other()
    {
        string source = File.ReadAllText(ClientFile());
        Match list = Regex.Match(source, @"FINAL_JOIN_ERRORS = new Map\(\[(?<body>.*?)\]\);", RegexOptions.Singleline);
        Assert.True(list.Success, "FINAL_JOIN_ERRORS was not found in gameHub.js");

        string[] keys = Regex.Matches(list.Groups["body"].Value, @"\[\s*'(?<key>[^']*)'\s*,").Select(m => m.Groups["key"].Value).ToArray();
        Assert.Equal(JoinRefusals.All.Order(), keys.Order());
    }
}
