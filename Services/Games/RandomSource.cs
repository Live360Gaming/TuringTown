using System.Security.Cryptography;

namespace TuringTown.Services.Games;

/// <summary>
/// The dice a game rolls: who is picked, in what order things come, when a bot acts and how well. The app uses
/// <see cref="CryptoRandomSource"/>, so nobody can predict a pick (the Saboteur, a bot's timing); a test can pass its own
/// to make a game repeatable. Room codes, tokens and prompt canaries do not use this: they must always be unguessable.
/// </summary>
public interface IRandomSource
{
    /// <summary>A whole number from 0 up to, not including, <paramref name="maxExclusive"/>.</summary>
    int Next(int maxExclusive);

    /// <summary>A whole number from <paramref name="minInclusive"/> up to, not including, <paramref name="maxExclusive"/>.</summary>
    int Next(int minInclusive, int maxExclusive);

    /// <summary>A number from 0 up to, not including, 1.</summary>
    double NextDouble();

    /// <summary>Puts <paramref name="items"/> in a random order, in place.</summary>
    void Shuffle<T>(Span<T> items);
}

/// <summary>The app's dice: the system's cryptographic random number generator.</summary>
public sealed class CryptoRandomSource : IRandomSource
{
    public static CryptoRandomSource Instance { get; } = new();

    public int Next(int maxExclusive) => RandomNumberGenerator.GetInt32(maxExclusive);

    public int Next(int minInclusive, int maxExclusive) => RandomNumberGenerator.GetInt32(minInclusive, maxExclusive);

    public double NextDouble() => RandomNumberGenerator.GetInt32(int.MaxValue) / (double)int.MaxValue;

    public void Shuffle<T>(Span<T> items) => RandomNumberGenerator.Shuffle(items);
}

public static class RandomSourceExtensions
{
    /// <summary>One of <paramref name="items"/>, at random.</summary>
    public static T Pick<T>(this IRandomSource random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

    /// <summary>
    /// <paramref name="items"/> in a random order. To break ties at random, shuffle first and then sort (the sort keeps
    /// the shuffled order among equals); never sort by a random key, which a fixed test source would make constant.
    /// </summary>
    public static T[] Shuffled<T>(this IRandomSource random, IEnumerable<T> items)
    {
        T[] all = items.ToArray();
        random.Shuffle(all.AsSpan());
        return all;
    }
}
