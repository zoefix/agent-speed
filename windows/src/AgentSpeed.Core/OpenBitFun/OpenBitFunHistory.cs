using System.Text;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>One date <c>D</c> of a ledger (METRICS 4.21 <i>History</i>): its record file and projection, in reading order.</summary>
internal sealed record OpenBitFunDate(string Ledger, string Date, IReadOnlyList<OpenBitFunLedgerFile> Files)
{
    /// <summary>The contribution key <c>&lt;ledger path&gt;#&lt;D&gt;</c>.</summary>
    public string Key => Ledger + "#" + Date;
}

/// <summary>
/// The daily history's view of OpenBitFun (METRICS 4.21 <i>History</i>, 8): every ledger file of every ledger, read with the live
/// rules but without waiting. A date's identity is the size and modification time of its files and of the <c>metadata.json</c> of
/// every session folder its records name. The session ids of each ledger file are kept by its stamp, and the session index between
/// analyses (each walk parses only the metadata that changed). Not thread-safe.
/// </summary>
internal sealed class OpenBitFunHistory
{
    private readonly Dictionary<string, (FileStamp Stamp, bool Readable, string[] Sessions)> _named = new(StringComparer.Ordinal);
    private readonly OpenBitFunIndex _index = new();

    public IReadOnlyList<string> Ledgers { get; private set; } = [];

    public IReadOnlyList<string> Homes { get; private set; } = [];

    /// <summary>Resolves the roots and walks the homes; the dates of every ledger, ledgers in list order, dates ascending.</summary>
    public List<OpenBitFunDate> Discover(IReadOnlyList<OpenBitFunRoot> roots)
    {
        (Ledgers, Homes) = OpenBitFunPaths.Resolve(roots);
        _index.Refresh(Homes);
        var dates = new List<OpenBitFunDate>();
        foreach (var ledger in Ledgers)
        {
            dates.AddRange(OpenBitFunLedger.Files(ledger).GroupBy(file => file.Date, StringComparer.Ordinal)
                .Select(group => new OpenBitFunDate(ledger, group.Key, [.. group])));
        }

        var present = dates.SelectMany(d => d.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _named.Keys.Where(path => !present.Contains(path)).ToList())
        {
            _named.Remove(gone);
        }

        return dates;
    }

    /// <summary>The <c>metadata.json</c> of every session folder the date's records name (records that are malformed included), ordinal.</summary>
    public List<string> SessionMetadata(OpenBitFunDate date)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in date.Files)
        {
            foreach (var id in Named(file).Sessions)
            {
                if (_index.Find(id) is { } session)
                {
                    paths.Add(session.MetadataPath);
                }
            }
        }

        return [.. paths];
    }

    /// <summary>The ledger files of the date that do not parse (as last read).</summary>
    public int UnreadableFiles(OpenBitFunDate date) => date.Files.Count(file => !Named(file).Readable);

    /// <summary>The date's identity: its files' bytes, and a hash of every file's and every named session metadata's stamp.</summary>
    public (long Size, long Identity) Identity(OpenBitFunDate date)
    {
        var text = new StringBuilder();
        foreach (var file in date.Files)
        {
            text.Append(file.Path).Append('=').Append(file.Stamp.ToString()).Append('\n');
        }

        foreach (var metadata in SessionMetadata(date))
        {
            text.Append(metadata).Append('=').Append(OpenBitFunFiles.Stamp(metadata)?.ToString() ?? "-").Append('\n');
        }

        return (date.Files.Sum(file => file.Stamp.Length), unchecked((long)KeyHash.Fnv1a(text.ToString())));
    }

    /// <summary>
    /// The date's responses (METRICS 4.21 <i>Timing</i> without waiting), in reading order: the record file before the projection,
    /// the first copy of a key kept; records with no usage emit nothing.
    /// </summary>
    public List<ParsedResponse> Responses(OpenBitFunDate date)
    {
        var responses = new List<ParsedResponse>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in date.Files)
        {
            var (read, _) = OpenBitFunLedger.Read(file.Path);
            foreach (var record in read.Records)
            {
                if (!seen.Add(record.Key) || record.Empty)
                {
                    continue;
                }

                var session = _index.Find(record.SessionId);
                var timing = OpenBitFunTimings.Of(record, session, null);
                var agent = session?.Folder ?? date.Ledger + "#" + record.SessionId;
                responses.Add(new ParsedResponse(record.Key, SourceKind.OpenBitFun, agent, record.Model, timing.StartMs, timing.EndMs, record.Tokens)
                {
                    FirstMs = timing.FirstMs,
                });
            }
        }

        return responses;
    }

    /// <summary>Forgets the turn documents an analysis read; the index itself is kept for the next one.</summary>
    public void Release()
    {
        foreach (var session in _index.All)
        {
            session.ForgetTurns();
        }
    }

    /// <summary>A ledger file's session ids, read again only when its stamp changed.</summary>
    private (bool Readable, string[] Sessions) Named(OpenBitFunLedgerFile file)
    {
        if (_named.TryGetValue(file.Path, out var known) && known.Stamp == file.Stamp)
        {
            return (known.Readable, known.Sessions);
        }

        var (read, _) = OpenBitFunLedger.Read(file.Path);
        var sessions = read.SessionIds.Distinct(StringComparer.Ordinal).ToArray();
        _named[file.Path] = (file.Stamp, read.Readable, sessions);
        return (read.Readable, sessions);
    }
}
