namespace Medinilla.Gateway;

internal sealed class ChargerAuthenticationRateLimiter(TimeProvider timeProvider)
{
    internal static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(1);
    internal const int PairLimit = 5;
    internal const int AddressLimit = 50;
    internal const int RefreshLimit = 5;
    internal const int MaxEntries = 10_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<(string Identity, string Address), Window> _pairs = new();
    private readonly Dictionary<string, Window> _addresses = new();
    private readonly Dictionary<string, Window> _refreshes = new();

    // The attempt counts before the password is checked. Counting only failures
    // afterwards would let any number of parallel guesses through.
    public bool TryBeginAttempt(string identity, string address)
    {
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (IsOverLimit(_pairs, (identity, address), now, AttemptWindow, PairLimit)
                || IsOverLimit(_addresses, address, now, AttemptWindow, AddressLimit))
            {
                return false;
            }

            Record(_pairs, (identity, address), now, AttemptWindow);
            return true;
        }
    }

    public void CancelAttempt(string identity, string address)
    {
        lock (_lock)
        {
            if (_pairs.TryGetValue((identity, address), out var entry))
            {
                entry.Timestamps.TryDequeue(out _);
            }
        }
    }

    public void RecordFailure(string address)
    {
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            Record(_addresses, address, now, AttemptWindow);
        }
    }

    public void RecordSuccess(string identity, string address)
    {
        lock (_lock)
        {
            _pairs.Remove((identity, address));
        }
    }

    public bool TryAcquireRefresh(string identity)
    {
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (IsOverLimit(_refreshes, identity, now, AttemptWindow, RefreshLimit))
            {
                return false;
            }

            Record(_refreshes, identity, now, AttemptWindow);
            return true;
        }
    }

    private static bool IsOverLimit<TKey>(
        Dictionary<TKey, Window> entries,
        TKey key,
        DateTimeOffset now,
        TimeSpan window,
        int limit)
        where TKey : notnull
    {
        if (!entries.TryGetValue(key, out var entry))
        {
            return false;
        }

        entry.Prune(now, window);
        if (entry.Timestamps.Count >= limit)
        {
            return true;
        }

        if (entry.Timestamps.Count == 0)
        {
            entries.Remove(key);
        }

        return false;
    }

    private static void Record<TKey>(
        Dictionary<TKey, Window> entries,
        TKey key,
        DateTimeOffset now,
        TimeSpan window)
        where TKey : notnull
    {
        if (entries.Count >= MaxEntries)
        {
            Prune(entries, now, window);
            if (entries.Count >= MaxEntries)
            {
                var oldest = entries
                    .OrderBy(entry => entry.Value.LastSeen)
                    .Select(entry => entry.Key)
                    .First();
                entries.Remove(oldest);
            }
        }

        if (!entries.TryGetValue(key, out var current))
        {
            current = new Window();
            entries[key] = current;
        }

        current.Prune(now, window);
        current.Timestamps.Enqueue(now);
        current.LastSeen = now;
    }

    private static void Prune<TKey>(
        Dictionary<TKey, Window> entries,
        DateTimeOffset now,
        TimeSpan window)
        where TKey : notnull
    {
        var expired = new List<TKey>();
        foreach (var (key, entry) in entries)
        {
            entry.Prune(now, window);
            if (entry.Timestamps.Count == 0)
            {
                expired.Add(key);
            }
        }

        foreach (var key in expired)
        {
            entries.Remove(key);
        }
    }

    private sealed class Window
    {
        public Queue<DateTimeOffset> Timestamps { get; } = new();

        public DateTimeOffset LastSeen { get; set; }

        public void Prune(DateTimeOffset now, TimeSpan window)
        {
            while (Timestamps.Count > 0 && now - Timestamps.Peek() >= window)
            {
                Timestamps.Dequeue();
            }
        }
    }
}
