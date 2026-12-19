using AgentSpeed.Core.IO.Sqlite;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// Retain one count per occupied second in memory. No command, task, recording, or identifier is selected.
/// Refresh the tail to catch delayed results, and periodically rebuild to pick up out-of-order events.
/// </summary>
internal sealed class SkydiveTimeline
{
    private readonly SortedDictionary<long, Bucket> _seconds = [];
    private long _lastFull;
    private long _lastRead;
    private long _midnight;
    private DateTime _stamp;
    private bool _closed;
    private long _recent;
    private SkydiveDay? _summary;
    private bool _active;
    private readonly Dictionary<long, int> _prior = [];
    public IReadOnlyList<SkydiveMinute> Minutes { get; private set; } = [];

    internal readonly record struct Bucket(long Commands, long Results, long Reasoning)
    {
        public static Bucket operator +(Bucket a, Bucket b) =>
            new(a.Commands + b.Commands, a.Results + b.Results, a.Reasoning + b.Reasoning);
    }

    public long Recent => _recent;
    public bool Active => _active;

    public bool Refresh(string path, long nowMs, long midnight, CancellationToken token = default)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        var wal = File.Exists(path + SqliteReadOnly.WalSuffix);
        if (wal && !File.Exists(path + "-shm"))
        {
            return false;
        }

        var full = _lastFull == 0 || _midnight != midnight || nowMs < _lastRead || nowMs - _lastFull >= 300_000;
        if (!full && !wal && _closed && !_active && _stamp == stamp && nowMs - _lastRead < 10_000)
        {
            return true;
        }

        var now = nowMs / 1000.0;
        // The quota estimator also needs completed days in the current weekly window.
        var since = full ? Math.Min(midnight / 1000, nowMs / 1000 - 7 * 86400) : _lastRead / 1000 - 30;
        var prior = new Dictionary<long, int>();
        long? nextSecond = null;
        using var db = SqliteReadOnly.Open(path, out var immutable, busyTimeoutMs: 0);
        using var query = db.Prepare("""
            SELECT created, CASE kind WHEN 'command' THEN 1 WHEN 'command_result' THEN 2 WHEN 'reasoning' THEN 3 END
            FROM history_items WHERE created >= ? AND created <= ? ORDER BY created DESC
            """);
        query.Bind(1, since).Bind(2, now);
        var tail = new SortedDictionary<long, Bucket>();
        long recent = 0;
        var active = false;
        while (query.Step())
        {
            token.ThrowIfCancellationRequested();
            var kind = query.GetInt64(1);
            if (kind == 0)
            {
                continue;
            }

            var created = query.GetDouble(0);
            active |= created > now - 10;
            if (kind == 1 && created > now - SkydiveActivity.WindowSeconds)
            {
                recent++;
            }

            var second = (long)created;
            if (created < midnight / 1000.0)
            {
                if (full && second != nextSecond)
                {
                    // DESC order. Assign bridged seconds to their own UTC minutes.
                    var gap = nextSecond - second;
                    var length = gap is > 1 and <= 5 && LocalDate(second) == LocalDate(nextSecond!.Value) ? gap.Value : 1;
                    AddSeconds(prior, second, length);
                    nextSecond = second;
                }
                continue;
            }

            tail[second] = tail.GetValueOrDefault(second) + (kind switch
            {
                1 => new Bucket(1, 0, 0),
                2 => new Bucket(0, 1, 0),
                _ => new Bucket(0, 0, 1),
            });
        }

        var changed = full;
        if (full)
        {
            _seconds.Clear();
            _prior.Clear();
            foreach (var item in prior)
            {
                _prior.Add(item.Key, item.Value);
            }
            _lastFull = nowMs;
        }
        else
        {
            for (var second = since; second <= _lastRead / 1000; second++)
            {
                if (!tail.ContainsKey(second))
                {
                    changed |= _seconds.Remove(second);
                }
            }
        }

        foreach (var item in tail)
        {
            if (_seconds.GetValueOrDefault(item.Key) != item.Value)
            {
                _seconds[item.Key] = item.Value;
                changed = true;
            }
        }

        if (changed)
        {
            _summary = null;
        }

        (_recent, _active, _midnight, _stamp, _closed, _lastRead) = (recent, active, midnight, stamp, immutable, nowMs);
        return true;
    }

    public static IEnumerable<SkydiveDay> Days(IReadOnlyList<SkydiveTimeline> accounts, TimeZoneInfo zone)
    {
        if (accounts.Count == 0)
        {
            yield break;
        }

        var buckets = accounts[0]._seconds;
        if (accounts.Count > 1)
        {
            buckets = new SortedDictionary<long, Bucket>(buckets);
            foreach (var account in accounts.Skip(1))
            {
                foreach (var pair in account._seconds)
                {
                    buckets[pair.Key] = buckets.GetValueOrDefault(pair.Key) + pair.Value;
                }
            }
        }

        foreach (var group in buckets.GroupBy(pair => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(pair.Key), zone).DateTime)))
        {
            yield return Summarize(group.Key, group, zone);
        }
    }

    private static DateTime LocalDate(long second) => DateTimeOffset.FromUnixTimeSeconds(second).LocalDateTime.Date;

    private static void AddSeconds(Dictionary<long, int> minutes, long first, long count)
    {
        for (var second = first; second < first + count; second++)
        {
            var minute = second / 60 * 60000;
            minutes[minute] = minutes.GetValueOrDefault(minute) + 1;
        }
    }

    public SkydiveDay Today(DateOnly day)
    {
        if (_summary is null)
        {
            var minutes = new Dictionary<long, int>(_prior);
            _summary = Summarize(day, _seconds, TimeZoneInfo.Local, minutes);
            Minutes = minutes.OrderBy(p => p.Key).Select(p => new SkydiveMinute(p.Key, p.Value)).ToArray();
        }
        return _summary;
    }

    private sealed class Totals
    {
        private Bucket _total;
        private long _active, _peak;

        public void Add(Bucket bucket, long seconds, long peak)
        {
            _total += bucket;
            _active += seconds;
            _peak = Math.Max(_peak, peak);
        }

        public SkydiveDay Read(DateOnly day) => new(day, _total.Commands, _total.Results, _total.Reasoning, _active, _peak);
    }

    private static SkydiveDay Summarize(DateOnly day, IEnumerable<KeyValuePair<long, Bucket>> buckets, TimeZoneInfo zone,
        Dictionary<long, int>? minutes = null)
    {
        var total = new Totals();
        var hours = new Dictionary<int, Totals>();
        var activity = new Dictionary<int, Totals>();
        var window = new Queue<(long Time, long Commands)>();
        long? previous = null;
        long recent = 0, lastMinute = -1;
        Totals? hour = null, minute = null;

        foreach (var (second, bucket) in buckets)
        {
            var gap = previous.HasValue ? second - previous.Value : 1;
            var length = gap <= 5 ? gap : 1;
            while (window.TryPeek(out var front) && front.Time <= second - SkydiveActivity.WindowSeconds)
            {
                recent -= window.Dequeue().Commands;
            }
            // Assign a rolling peak to the slot in which it occurred, even across a minute boundary.
            window.Enqueue((second, bucket.Commands));
            recent += bucket.Commands;
            total.Add(bucket, length, recent);
            if (minutes is not null)
            {
                AddSeconds(minutes, second - length + 1, length);
            }

            if (second / 60 != lastMinute)
            {
                // Split a bridged gap at the local minute boundary. There can be at most one.
                var earlier = Math.Max(0, length - (second % 60 + 1));
                if (earlier > 0)
                {
                    hour!.Add(default, earlier, 0);
                    minute!.Add(default, earlier, 0);
                    length -= earlier;
                }

                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(second), zone);
                var key = local.Hour * 60 + local.Minute;
                if (!hours.TryGetValue(local.Hour, out hour))
                {
                    hour = hours[local.Hour] = new Totals();
                }
                if (!activity.TryGetValue(key, out minute))
                {
                    minute = activity[key] = new Totals();
                }
                lastMinute = second / 60;
            }
            hour!.Add(bucket, length, recent);
            minute!.Add(bucket, length, recent);
            previous = second;
        }

        return total.Read(day) with
        {
            Hours = hours.ToDictionary(p => p.Key, p => p.Value.Read(day)),
            MinuteActivity = activity.ToDictionary(p => p.Key, p => p.Value.Read(day)),
        };
    }
}
