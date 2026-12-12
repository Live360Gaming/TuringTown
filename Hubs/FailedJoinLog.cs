namespace TuringTown.Hubs;

/// <summary>
/// Refused joins per client address, over a sliding window, for <see cref="HubThrottleFilter"/>. A connection that is
/// closed after too many refused joins can simply reconnect; this stops the same address from going on guessing room
/// codes. The limit is far above a party: every phone on one Wi-Fi shares the address, and after a server restart each
/// of them is refused about once or twice (its saved seat is gone) before it joins again.
/// </summary>
public sealed class FailedJoinLog(TimeProvider time)
{
    internal const int AddressLimit = 60;
    internal static readonly TimeSpan AddressWindow = TimeSpan.FromMinutes(10);
    // Addresses kept before the old ones are swept out (each holds at most AddressLimit times).
    private const int SweepAbove = 10_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _byAddress = [];

    /// <summary>True while <paramref name="address"/> has had <see cref="AddressLimit"/> joins refused within the window.</summary>
    public bool IsBlocked(string address)
    {
        lock (_lock)
        {
            if (!_byAddress.TryGetValue(address, out Queue<DateTimeOffset>? refused)) return false;
            Trim(refused, time.GetUtcNow());
            return refused.Count >= AddressLimit;
        }
    }

    /// <summary>Notes one refused join from <paramref name="address"/>.</summary>
    public void Record(string address)
    {
        lock (_lock)
        {
            DateTimeOffset now = time.GetUtcNow();
            if (!_byAddress.TryGetValue(address, out Queue<DateTimeOffset>? refused))
            {
                if (_byAddress.Count >= SweepAbove) Sweep(now);
                _byAddress[address] = refused = new Queue<DateTimeOffset>();
            }
            Trim(refused, now);
            // Past the limit nothing more needs counting: the address stays blocked until its oldest refusals age out.
            if (refused.Count < AddressLimit) refused.Enqueue(now);
        }
    }

    private static void Trim(Queue<DateTimeOffset> refused, DateTimeOffset now)
    {
        while (refused.Count > 0 && now - refused.Peek() >= AddressWindow) refused.Dequeue();
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach ((string address, Queue<DateTimeOffset> refused) in _byAddress.ToArray())
        {
            Trim(refused, now);
            if (refused.Count == 0) _byAddress.Remove(address);
        }
    }
}
