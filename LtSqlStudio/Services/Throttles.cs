using System.Collections.Concurrent;

namespace LtSqlStudio.Services;

/// <summary>Apribojimai, kuriuos galima keisti faile appsettings.json (skiltis „Limits“).</summary>
public sealed class LimitsOptions
{
    /// <summary>Kiek duomenų bazių gali turėti paprastas vartotojas (administratoriui ribos nėra). 0 = be ribos.</summary>
    public int MaxDatabasesPerUser { get; set; } = 10;

    /// <summary>Kiek klausimų lietuvių kalba vartotojas gali užduoti per minutę (saugo DI kvotą). 0 = be ribos.</summary>
    public int AskPerMinute { get; set; } = 10;
}

/// <summary>
/// Saugo nuo slaptažodžių spėliojimo: po 5 nesėkmingų bandymų per 15 minučių tam pačiam vartotojo vardui
/// ir IP adresui prisijungti galima tik po 5 minučių. Būsena laikoma atmintyje (programai užsidarius išvaloma).
/// </summary>
public sealed class LoginThrottle
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);

    private sealed class Entry
    {
        public int Failures;
        public DateTime FirstFailure;
        public DateTime? LockedUntil;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public bool IsLocked(string key, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (!_entries.TryGetValue(key, out var entry))
            return false;

        lock (entry)
        {
            if (entry.LockedUntil is { } until && until > DateTime.UtcNow)
            {
                remaining = until - DateTime.UtcNow;
                return true;
            }
        }

        return false;
    }

    public void Fail(string key)
    {
        if (_entries.Count > 5000)
            Prune();

        var entry = _entries.GetOrAdd(key, _ => new Entry());
        lock (entry)
        {
            var now = DateTime.UtcNow;
            if (entry.Failures == 0 || now - entry.FirstFailure > Window)
            {
                entry.Failures = 0;
                entry.FirstFailure = now;
            }

            entry.Failures++;
            if (entry.Failures >= MaxFailures)
            {
                entry.LockedUntil = now + LockTime;
                entry.Failures = 0;
            }
        }
    }

    public void Reset(string key) => _entries.TryRemove(key, out _);

    private void Prune()
    {
        var now = DateTime.UtcNow;
        foreach (var (key, entry) in _entries)
        {
            lock (entry)
            {
                var expired = entry.LockedUntil is null
                    ? now - entry.FirstFailure > Window
                    : entry.LockedUntil < now;
                if (expired)
                    _entries.TryRemove(key, out _);
            }
        }
    }
}

/// <summary>Riboja, kiek klausimų vartotojas gali užduoti per laiko langą (slenkantis langas atmintyje).</summary>
public sealed class AskThrottle
{
    private readonly ConcurrentDictionary<long, Queue<DateTime>> _hits = new();

    public bool TryAcquire(long userId, int max, TimeSpan window, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (max <= 0)
            return true;

        var queue = _hits.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (queue)
        {
            var now = DateTime.UtcNow;
            while (queue.Count > 0 && now - queue.Peek() > window)
                queue.Dequeue();

            if (queue.Count >= max)
            {
                retryAfter = window - (now - queue.Peek());
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }
}
