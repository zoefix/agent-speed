using System.Text;
using System.Text.Json;

namespace AgentSpeed.Core.Quota.Local;

/// <summary>
/// Qianwen Go's points-account cache (QUOTAS 9.11). Never open LevelDB as a database: doing so would
/// take the app's lock and could create log files. The quota switch controls this reader independently.
/// </summary>
public sealed class QianwenGoQuotaReader(string folder)
{
    private const long CacheLifetimeMs = 10 * 60_000;
    private const int MaxFiles = 128;
    private const int MaxFileBytes = 32 << 20;
    private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);
    private long? _lastCheck;
    private QuotaSnapshot? _snapshot;
    private (string File, long Length, DateTime Time)[]? _files;

    internal Func<string, Stream> OpenFile { get; init; } = static path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Qianwen", "User Data", "Default", "Local Storage", "leveldb");

    public void Reset()
    {
        _lastCheck = null;
        _files = null;
        _snapshot = null;
    }

    public QuotaSnapshot? Poll(long now)
    {
        if (_lastCheck is { } last && now >= last && now - last < 30_000)
        {
            return _snapshot;
        }

        _lastCheck = now;
        try
        {
            var files = new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(f => f.Extension is ".ldb" or ".log" && Path.GetFileNameWithoutExtension(f.Name).All(char.IsAsciiDigit))
                .Take(MaxFiles + 1).Select(f => (File: f.FullName, f.Length, Time: f.LastWriteTimeUtc))
                .OrderBy(f => f.File, StringComparer.Ordinal).ToArray();
            if (files.Length > MaxFiles || files.Any(f => f.Length > MaxFileBytes) || files.Sum(f => f.Length) > 128L << 20)
            {
                _files = null;
                _snapshot = null;
                return null;
            }

            if (_files is not null && files.SequenceEqual(_files))
            {
                return _snapshot;
            }

            var cache = new QianwenPointsCache();
            foreach (var (path, length, _) in files)
            {
                using var stream = OpenFile(path);
                if (path.EndsWith(".log", StringComparison.Ordinal))
                {
                    cache.ReadLog(stream, (int)length);
                }
                else
                {
                    cache.ReadTable(stream, length);
                }
            }

            _files = files;
            _snapshot = cache.Snapshot;
        }
        catch (Exception e) when (e is FileNotFoundException or EndOfStreamException)
        {
            // Qianwen compacted a file away after the listing: keep the last value and list the folder again.
            _files = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Rotation, corruption or a changed format: retry at the next poll. Never log keys or values.
            _files = null;
            _snapshot = null;
        }

        return _snapshot;
    }

    internal static QuotaSnapshot? Parse(ReadOnlySpan<byte> value)
    {
        if (value.Length is < 2 or > 131072 || value[0] > 1)
        {
            return null;
        }

        try
        {
            // Blink serializes localStorage strings as a tag followed by UTF-16LE (0) or Latin-1 (1).
            using var doc = JsonDocument.Parse((value[0] == 0 ? Utf16 : Encoding.Latin1).GetString(value[1..]));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !Integer(root, "expireAt", out var expires)
                || expires <= CacheLifetimeMs || expires > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
                || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var observed = expires - CacheLifetimeMs;
            var windows = new List<QuotaWindow>(2);
            foreach (var scope in scopes.EnumerateArray())
            {
                if (scope.ValueKind != JsonValueKind.Object || !scope.TryGetProperty("scope", out var name)
                    || name.ValueKind != JsonValueKind.String || !scope.TryGetProperty("usedPercent", out var percent)
                    || percent.ValueKind != JsonValueKind.Number || !percent.TryGetDouble(out var used)
                    || !double.IsFinite(used) || used is < 0 or > 100)
                {
                    continue;
                }

                var kind = name.GetString() switch
                {
                    "5H" => QuotaWindowKind.FiveHour,
                    "WEEKLY" => QuotaWindowKind.SevenDay,
                    _ => (QuotaWindowKind?)null,
                };
                if (kind is null || windows.Any(w => w.Kind == kind))
                {
                    continue;
                }

                // Before first use the 5h window has no countdown. refreshAt is then the observation itself.
                long? reset = Integer(scope, "refreshAt", out var at) && at > observed + 1000
                    && at <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ? at : null;
                windows.Add(QuotaWindow.Of(kind.Value, used, reset));
            }

            return windows.Count == 0 ? null : new QuotaSnapshot(SourceKind.QianwenGo, observed, QuotaWindows.Ordered(windows))
            {
                AvailablePoints = Integer(data, "totalBalance", out var points) && points >= 0 ? points : null,
            };
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool Integer(JsonElement obj, string key, out long number)
    {
        number = 0;
        return obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out number);
    }
}
