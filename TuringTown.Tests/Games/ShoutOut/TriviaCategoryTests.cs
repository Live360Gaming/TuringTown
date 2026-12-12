using TuringTown.Models;
using TuringTown.Services.Ai;
using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>Makes up categories like the AI would, and writes every question in the first category it is asked for.</summary>
internal sealed class MadeUpTrivia(params (string Name, string Genre)[] made) : ITriviaGenerator
{
    public List<CategoryRequest> Requests { get; } = [];

    public Task<IReadOnlyList<TriviaCategory>> CategoriesAsync(CategoryRequest request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request);
        return Task.FromResult<IReadOnlyList<TriviaCategory>>(made.Select(m => new TriviaCategory("", m.Name, m.Genre)).ToArray());
    }

    public Task<IReadOnlyList<TriviaQuestion>> GenerateAsync(TriviaRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TriviaQuestion>>(Enumerable.Range(1, request.Count)
            .Select(i => new TriviaQuestion(request.Categories[0].Id, $"Made up question number {i}?",
                [$"Right {i}", $"Wrong {i}a", $"Wrong {i}b", $"Wrong {i}c"], 0, TriviaDifficulty.Easy, false))
            .ToArray());
}

public class TriviaCategoryTests
{
    private static readonly ContentPolicy Family = new(FamilyFriendly: true);

    [Fact]
    public void The_usable_made_up_categories_come_first_and_the_built_in_ones_fill_the_rest()
    {
        TriviaCategory[] made =
        [
            new("", "90s cartoons", "tv"),
            new("", "A category name that is far too long to fit", "tv"),
            new("", "Pizza toppings", "not-a-genre"),
            new("", "90S CARTOONS", "tv"),
            new("", "Famous movie robots", "movies")
        ];

        IReadOnlyList<TriviaCategory> offer = TriviaCategories.Offer(made, 6, new TestRandom(() => 0.5));

        Assert.Equal(6, offer.Count);
        Assert.Equal([("x1", "90s cartoons", "tv"), ("x2", "Famous movie robots", "movies")],
            offer.Take(2).Select(c => (c.Id, c.Name, c.Genre!)));
        Assert.All(offer.Skip(2), c => Assert.NotNull(TriviaCategories.Find(c.Id)));
        Assert.Equal(6, offer.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(6, TriviaCategories.Offer([], 6, new TestRandom(() => 0.5)).Count);
    }

    [Fact]
    public void The_model_s_categories_are_read_and_a_question_in_one_is_valid()
    {
        IReadOnlyList<TriviaCategory> parsed = FoundryTriviaGenerator.ParseCategories(
            """{"categories":[{"name":"Board games","genre":"games"},{"name":"Things in space","genre":"science"}]}""");
        Assert.Equal([("Board games", "games"), ("Things in space", "science")], parsed.Select(c => (c.Name, c.Genre!)));

        TriviaCategory own = new("x1", "Board games", "games");
        TriviaQuestion q = new("x1", "Which board game has a top hat token?", ["Monopoly", "Clue", "Risk", "Sorry!"], 0, TriviaDifficulty.Easy, false);
        Assert.False(TriviaValidator.IsValid(q, Family));
        Assert.True(TriviaValidator.IsValid(q, Family, [own]));
    }

    [Fact]
    public void The_built_in_bank_fills_a_made_up_category_from_its_genre()
    {
        TriviaRequest request = new([new TriviaCategory("x1", "Pixar heroes", "disney")], [], 3, Family);
        IReadOnlyList<TriviaQuestion> filled = BuiltInTrivia.Complete([], request, new TestRandom(() => 0.5));
        Assert.Equal(3, filled.Count);
        Assert.All(filled, q => Assert.Equal("disney", q.CategoryId));
    }

    [Fact]
    public async Task The_room_votes_on_the_made_up_categories_and_the_question_shows_its_name_but_never_its_genre()
    {
        MadeUpTrivia trivia = new(("90s cartoons", "tv"), ("Pizza toppings", "food"), ("Famous movie robots", "movies"),
            ("Board games", "games"), ("Pop divas", "music"), ("Things in space", "science"));
        ShoutOutHarness h = new(humans: 2, trivia: trivia);
        await h.ToFirstQuestionAsync();

        CategoriesData vote = (CategoriesData)h.States.Last(s => s.Stage == ShoutOutStages.Categories).Data!;
        Assert.Equal(["90s cartoons", "Pizza toppings", "Famous movie robots", "Board games", "Pop divas", "Things in space"],
            vote.Categories.Select(c => c.Name));
        Assert.Equal("90s cartoons", h.Question.Category);
        Assert.DoesNotContain(h.Messages, m => m.Json.Contains("\"genre\"", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(vote.Categories.Select(c => c.Name), h.Room.GameMemory<ShoutOutRoomMemory>(ShoutOutModule.Id).RecentCategories);
        Assert.Empty(trivia.Requests[0].Recent);
    }
}
