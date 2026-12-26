using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging.Abstractions;
using TuringTown.Models;
using TuringTown.Services.Ai;

namespace TuringTown.Tests.Baselines;

/// <summary>
/// What each AI fallback promises today, pinned before the AI wiring moves into the games: a failing call gets the
/// safe answer, a call that ignores its token still ends on time (for the wrappers that promise it), the caller's own
/// cancellation is never swallowed, and the fallback is counted under its kind. Other files cover the rest
/// (SecrecyAndIdentityTests, BotPlumbingTests, GameNightAiTests, ShoutOutFlowTests).
/// </summary>
public class AiFallbackBaselineTests
{
    private static readonly ContentPolicy Family = new(true);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Plenty = TimeSpan.FromSeconds(5);

    /// <summary>Never answers and ignores its token: only the wrapper's own timer can end the call.</summary>
    private static Task<T> Stubborn<T>() => new TaskCompletionSource<T>().Task;

    private sealed class StubbornHost : IShowHost
    {
        public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) => Stubborn<IReadOnlyList<string>>();
        public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) => Stubborn<string?>();
    }

    private sealed class BrokenHost : IShowHost
    {
        public Task<IReadOnlyList<string>> PlanAsync(ShowRequest request, CancellationToken ct) => throw new InvalidOperationException("down");
        public Task<string?> TopicAsync(TopicRequest request, CancellationToken ct) => throw new InvalidOperationException("down");
    }

    private sealed class StubbornTrivia : ITriviaGenerator
    {
        public Task<IReadOnlyList<TriviaQuestion>> GenerateAsync(TriviaRequest request, CancellationToken ct) => Stubborn<IReadOnlyList<TriviaQuestion>>();
    }

    private sealed class StubbornPrompts : IWittyPromptGenerator
    {
        public Task<IReadOnlyList<WittyPrompt>> GenerateAsync(WittyPromptRequest request, CancellationToken ct) => Stubborn<IReadOnlyList<WittyPrompt>>();
    }

    private sealed class StubbornWitty : IWittyBotAgent
    {
        public Task<string?> WriteAnswerAsync(WittyAnswerRequest request, CancellationToken ct) => Stubborn<string?>();
        public Task<string?> VoteAsync(WittyVoteRequest request, CancellationToken ct) => Stubborn<string?>();
        public Task<string?> ChatAsync(WittyChatRequest request, CancellationToken ct) => Stubborn<string?>();
    }

    /// <summary>Honours its token, but would otherwise never answer.</summary>
    private sealed class PatientAgent : IBotAgent
    {
        public async Task<string?> WriteAnswerAsync(AnswerRequest request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return "never";
        }

        public async Task<string?> NextChatMessageAsync(ChatRequest request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return "never";
        }
    }

    /// <summary>Counts the <c>ai.fallbacks</c> measurements by kind while it lives.</summary>
    private sealed class FallbackCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        public ConcurrentQueue<string?> Kinds { get; } = new();

        public FallbackCounter()
        {
            // Create the counters first: they are made lazily, and must not be made from inside the listener's callback.
            string name = AiMetrics.Fallbacks.Name;
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == AiMetrics.MeterName && instrument.Name == name) listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                    if (tag.Key == "kind") Kinds.Enqueue(tag.Value as string);
            });
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }

    private static TriviaRequest TriviaFor(int count) => new(TriviaCategories.All.Take(2).ToArray(), [], count, Family);

    // ---------------------------------------------------------------- the show host

    [Fact]
    public async Task A_show_host_that_ignores_its_token_leaves_it_to_the_built_in_content_on_time()
    {
        using FallbackCounter counter = new();
        FallbackShowHost host = new(new StubbornHost(), Short, Short, NullLogger.Instance);

        IReadOnlyList<string> plan = await host.PlanAsync(new ShowRequest(Family, 4), default).WaitAsync(Plenty);
        string? topic = await host.TopicAsync(new TopicRequest(Family, []), default).WaitAsync(Plenty);

        Assert.Empty(plan); // the engine plays on its built-in prompts
        Assert.Null(topic); // no live prompt: the planned one stays
        Assert.Contains("show_plan", counter.Kinds);
        Assert.Contains("show_topic", counter.Kinds);
    }

    [Fact]
    public async Task A_failing_show_host_leaves_it_to_the_built_in_content()
    {
        FallbackShowHost host = new(new BrokenHost(), Long, Long, NullLogger.Instance);

        Assert.Empty(await host.PlanAsync(new ShowRequest(Family, 4), default));
        Assert.Null(await host.TopicAsync(new TopicRequest(Family, []), default));
    }

    [Fact]
    public async Task Cancelling_the_caller_of_the_show_host_is_not_swallowed()
    {
        FallbackShowHost host = new(new StubbornHost(), Long, Long, NullLogger.Instance);
        using CancellationTokenSource cts = new();
        Task<IReadOnlyList<string>> call = host.PlanAsync(new ShowRequest(Family, 4), cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Plenty));
    }

    // ---------------------------------------------------------------- trivia

    [Fact]
    public async Task A_trivia_generator_that_ignores_its_token_is_given_up_on_time()
    {
        FallbackTriviaGenerator trivia = new(new StubbornTrivia(), Short, NullLogger.Instance);

        IReadOnlyList<TriviaQuestion> questions = await trivia.GenerateAsync(TriviaFor(4), default).WaitAsync(Plenty);

        // No questions: the engine fills in from the built-in bank (BuiltInTrivia.Complete).
        Assert.Empty(questions);
    }

    [Fact]
    public async Task Cancelling_the_caller_of_the_trivia_generator_is_not_swallowed()
    {
        FallbackTriviaGenerator trivia = new(new StubbornTrivia(), Long, NullLogger.Instance);
        using CancellationTokenSource cts = new();
        Task<IReadOnlyList<TriviaQuestion>> call = trivia.GenerateAsync(TriviaFor(4), cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Plenty));
    }

    // ---------------------------------------------------------------- Witty Bits

    [Fact]
    public async Task A_prompt_generator_that_ignores_its_token_is_given_up_on_time()
    {
        FallbackWittyPromptGenerator prompts = new(new StubbornPrompts(), Short, NullLogger.Instance);

        IReadOnlyList<WittyPrompt> picked = await prompts.GenerateAsync(new WittyPromptRequest(3, Family), default).WaitAsync(Plenty);

        // No prompts: the engine uses the built-in ones.
        Assert.Empty(picked);
    }

    [Fact]
    public async Task Cancelling_the_caller_of_the_prompt_generator_is_not_swallowed()
    {
        FallbackWittyPromptGenerator prompts = new(new StubbornPrompts(), Long, NullLogger.Instance);
        using CancellationTokenSource cts = new();
        Task<IReadOnlyList<WittyPrompt>> call = prompts.GenerateAsync(new WittyPromptRequest(3, Family), cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Plenty));
    }

    [Fact]
    public async Task A_witty_bot_that_ignores_its_token_gets_the_scripted_answer_and_vote_on_time()
    {
        FallbackWittyBotAgent bot = new(new StubbornWitty(), new ScriptedWittyBotAgent(), Short, Short, NullLogger.Instance);
        BotKey key = new(Guid.NewGuid(), Guid.NewGuid());
        string prompt = BuiltInWittyPrompts.Pick(Family, 1)[0].Text;

        string? answer = await bot.WriteAnswerAsync(new WittyAnswerRequest(key, "Red Apple", prompt, [], 80, Family), default).WaitAsync(Plenty);
        string? vote = await bot.VoteAsync(new WittyVoteRequest(key, "Red Apple", prompt, [new WittyEntry("a", "one", false), new WittyEntry("b", "two", false)], Family), default)
            .WaitAsync(Plenty);

        Assert.False(string.IsNullOrWhiteSpace(answer));
        Assert.Contains(vote, new[] { "a", "b" });
    }

    [Fact]
    public async Task Cancelling_the_caller_of_a_witty_bot_is_not_swallowed()
    {
        FallbackWittyBotAgent bot = new(new StubbornWitty(), new ScriptedWittyBotAgent(), Long, Long, NullLogger.Instance);
        using CancellationTokenSource cts = new();
        Task<string?> call = bot.WriteAnswerAsync(new WittyAnswerRequest(new BotKey(Guid.NewGuid(), Guid.NewGuid()), "Red Apple", "Why?", [], 80, Family), cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Plenty));
    }

    // ---------------------------------------------------------------- Turing Town's bot

    [Fact]
    public async Task A_slow_bot_gives_nothing_for_a_card_or_a_line_and_counts_each_kind()
    {
        using FallbackCounter counter = new();
        FallbackBotAgent agent = new(new PatientAgent(), new AgentTimeouts(Short, Short));
        BotContext context = TestContext.For("Red Apple");

        // The engine writes the card itself.
        Assert.Null(await agent.WriteAnswerAsync(AiKit.Answer(context), default).WaitAsync(Plenty));
        Assert.Contains("answer", counter.Kinds);

        // A canned line in the middle of an AI conversation would itself be a tell, so a slow chat turn says nothing.
        Assert.Null(await agent.NextChatMessageAsync(TestContext.Chat(context), default).WaitAsync(Plenty));
        Assert.Contains("chat", counter.Kinds);
    }

    [Fact]
    public async Task Cancelling_the_caller_of_the_bot_is_not_swallowed()
    {
        FallbackBotAgent agent = new(new PatientAgent(), new AgentTimeouts(Long, Long));
        using CancellationTokenSource cts = new();
        Task<string?> call = agent.WriteAnswerAsync(AiKit.Answer(TestContext.For("Red Apple")), cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Plenty));
    }
}
