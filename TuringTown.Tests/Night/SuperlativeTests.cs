using TuringTown.Models;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

public class SuperlativeTests
{
    private static readonly Guid Ann = Guid.NewGuid(), Bob = Guid.NewGuid(), Cy = Guid.NewGuid(), Dee = Guid.NewGuid();

    private static readonly Standing[] Standings =
        [new(Ann, "Ann", 3000), new(Bob, "Bob", 1200), new(Cy, "Cy", 900), new(Dee, "Dee", 0)];

    [Fact]
    public void The_top_scorer_comes_first_and_nobody_gets_two_awards()
    {
        Accolade[] offered =
        [
            new("Funniest", Ann, 9, "9 votes"), new("Funniest", Bob, 4, "4 votes"),
            new("Trivia brain", Bob, 5, "5 right"), new("Trivia brain", Cy, 3, "3 right"),
            new("Most suspected", Cy, 6, "6 votes"), new("Most suspected", Dee, 2, "2 votes")
        ];

        IReadOnlyList<Superlative> picked = Superlatives.Pick(offered, Standings);

        Assert.Equal([(Superlatives.Mvp, "Ann"), ("Funniest", "Bob"), ("Trivia brain", "Cy"), ("Most suspected", "Dee")],
            picked.Select(s => (s.Title, s.Alias)));
        Assert.Equal(picked.Count, picked.Select(s => s.PlayerId).Distinct().Count());
        Assert.Equal("3,000 points", picked[0].Reason, ignoreCase: true, ignoreWhiteSpaceDifferences: true, ignoreLineEndingDifferences: true,
            ignoreAllWhiteSpace: true);
    }

    [Fact]
    public void An_award_with_no_free_candidate_is_dropped_and_ties_go_to_the_earlier_alias()
    {
        Accolade[] offered = [new("Funniest", Ann, 9, "x"), new("Trivia brain", Cy, 2, "x"), new("Trivia brain", Bob, 2, "x")];
        Assert.Equal([(Superlatives.Mvp, "Ann"), ("Trivia brain", "Bob")], Superlatives.Pick(offered, Standings).Select(s => (s.Title, s.Alias)));
        Assert.Empty(Superlatives.Pick([], [new(Ann, "Ann", 0)]));
        Assert.Equal(2, Superlatives.Pick(offered, Standings, max: 2).Count);
    }
}
