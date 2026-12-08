using TuringTown.Services.Games;

namespace TuringTown.Tests;

/// <summary>
/// Dice for a test: <see cref="NextDouble"/> comes from the given function (a fixed value or a seeded
/// <see cref="Random"/>), and every other roll stays the app's real dice, so only what the test pins is pinned.
/// </summary>
internal sealed class TestRandom(Func<double> nextDouble) : IRandomSource
{
    public int Next(int maxExclusive) => CryptoRandomSource.Instance.Next(maxExclusive);

    public int Next(int minInclusive, int maxExclusive) => CryptoRandomSource.Instance.Next(minInclusive, maxExclusive);

    public double NextDouble() => nextDouble();

    public void Shuffle<T>(Span<T> items) => CryptoRandomSource.Instance.Shuffle(items);
}
