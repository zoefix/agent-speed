using System.Globalization;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.CommandCode;

/// <summary>
/// Command Code transcript state machine (METRICS 4.22): a version 3 header, rounds appended after their tools ran, responses keyed
/// by entry id and time, the effort of each call (EXECUTION-MODES, Command Code) and its tool calls (METRICS 6.10).
/// </summary>
internal sealed class CommandCodeParser : TranscriptParser<CommandCodeLine>
{
    /// <summary>Entries this much older than the header were copied from another session (forks, clones).</summary>
    public const long CopiedHistoryMs = 2000;

    /// <summary>A header is read from at most this many bytes at the file's start.</summary>
    private const int HeaderProbeBytes = 64 * 1024;

    private readonly Dictionary<string, ParsedResponse> _responses = new(StringComparer.Ordinal);
    private bool _headerSeen;
    private bool _headerProbed;
    private bool _unsupported;
    private long? _headerMs;
    private long? _pendingStartMs;

    public CommandCodeParser(string agentId, IDeduper deduper)
        : base(agentId, deduper, SourceKind.CommandCode)
    {
        SetSource(SourceKind.CommandCode);
    }

    public override void Reset()
    {
        base.Reset();
        _responses.Clear();
        _headerSeen = false;
        _headerProbed = false;
        _unsupported = false;
        _headerMs = null;
        _pendingStartMs = null;
        SetSource(SourceKind.CommandCode);
    }

    /// <summary>
    /// Reading that starts at an offset above 0 first takes the header from the file's first line (METRICS 4.22). Runs on the
    /// reading thread; the header is applied before the batch's lines.
    /// </summary>
    public override void PrepareBatch(ILineBatch batch, long startOffset)
    {
        if (startOffset <= 0 || _headerSeen || _headerProbed || batch is not Batch lines)
        {
            return;
        }

        _headerProbed = true;
        lines.Header = ReadHeader(AgentId);
    }

    public override ILineBatch NewBatch() => new Batch(this);

    public override void Apply(in CommandCodeLine line, IResponseSink sink)
    {
        if (line.Status == LineStatus.Malformed)
        {
            CountMalformed();
            return;
        }

        if (line.Status != LineStatus.Valid)
        {
            return;
        }

        if (line.Kind == CommandCodeEntryKind.Session)
        {
            ApplyHeader(in line);
            return;
        }

        if (!_headerSeen || _unsupported || line.Id is null || line.TimestampMs is not { } ts
            || (_headerMs is { } header && ts < header - CopiedHistoryMs))
        {
            return;
        }

        Touch(ts);
        switch (line.Kind)
        {
            case CommandCodeEntryKind.Message when line.Role == CommandCodeRole.Assistant:
                ApplyAssistant(in line, ts, sink);
                break;
            case CommandCodeEntryKind.Message when line.Role == CommandCodeRole.User:
                ApplyUser(in line, ts);
                break;
            case CommandCodeEntryKind.EffortChange:
                Modes = ExecutionModes.Of(ExecutionModeNative.Effort(line.Effort, ExecutionModeEvidence.Selected, ExecutionModeScope.Session));
                break;

            // Command Code keeps an effort per model; the new model's is not written until a call or an effort_change.
            case CommandCodeEntryKind.ModelChange:
                Modes = ExecutionModes.Empty;
                break;
        }
    }

    protected override CommandCodeLine Extract(ReadOnlySpan<byte> line) => CommandCodeLineReader.Read(line);

    /// <summary>The file's first line when it is a <c>session</c> header, else a blank line.</summary>
    internal static CommandCodeLine ReadHeader(string path)
    {
        try
        {
            using var handle = TranscriptTailer.Open(path);
            var buffer = new byte[(int)Math.Min(RandomAccess.GetLength(handle), HeaderProbeBytes)];
            var span = buffer.AsSpan(0, RandomAccess.Read(handle, buffer, 0));
            var newline = span.IndexOf((byte)'\n');
            var line = CommandCodeLineReader.Read(newline < 0 ? span : span[..newline]);
            if (line is { Status: LineStatus.Valid, Kind: CommandCodeEntryKind.Session })
            {
                return line;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return new CommandCodeLine { Status = LineStatus.Blank };
    }

    // Only the first header counts; one of another version makes the whole file contribute nothing.
    private void ApplyHeader(in CommandCodeLine line)
    {
        if (_headerSeen)
        {
            return;
        }

        _headerSeen = true;
        if (!line.Supported)
        {
            _unsupported = true;
            return;
        }

        _headerMs = line.TimestampMs;
        SetProjectFromCwd(line.Cwd);
        if (line.TimestampMs is { } ts)
        {
            Touch(ts);
        }
    }

    // A tool-result entry is written when the round's tools ran, and the next request starts right after it; any other input
    // starts the next request at its createdAt. Without one (a run's error note) the run is over.
    private void ApplyUser(in CommandCodeLine line, long ts)
    {
        if (line.HasToolResult)
        {
            _pendingStartMs = ts;
            SetPhase(AgentPhase.Generating, ts, ts);
        }
        else
        {
            _pendingStartMs = line.CreatedMs;
            if (line.CreatedMs is null)
            {
                SetPhase(AgentPhase.Idle, ts, null);
            }
        }

        RecordTools(in line.Tools, ts);
    }

    private void ApplyAssistant(in CommandCodeLine line, long ts, IResponseSink sink)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"commandcode:{line.Id}:{ts}");
        if (Deduper.TryGetOwner(key, out var owner) && !string.Equals(owner, AgentId, StringComparison.Ordinal))
        {
            return;
        }

        var startMs = _pendingStartMs;
        _pendingStartMs = null;
        var endMs = line.CreatedMs ?? ts;
        if (line.Tokens is { } tokens)
        {
            // The call's own effort, or none when it was sent without one, is its only fact and the context's (EXECUTION-MODES).
            var modes = ExecutionModes.Of(ExecutionModeNative.Effort(line.Effort, ExecutionModeEvidence.Recorded, ExecutionModeScope.Request));
            Modes = modes;
            Emit(key, startMs, endMs, tokens, line.Model, modes, sink);
            if (line.Model is not null && !string.Equals(Model, line.Model, StringComparison.Ordinal))
            {
                Model = line.Model;
                MarkChanged();
            }
        }

        // The entry is written after its tools ran: a call's time is its response's end (METRICS 6.10).
        RecordTools(in line.Tools, endMs);
        SetPhase(line.HasToolUse ? AgentPhase.Tools : AgentPhase.Idle, ts, null);
    }

    private void Emit(string key, long? startMs, long endMs, TokenCounts tokens, string? model, ExecutionModes modes, IResponseSink sink)
    {
        var isCompletion = Deduper.TryClaim(key, AgentId, out _);
        var response = new ParsedResponse(key, SourceKind.CommandCode, AgentId, model, startMs, endMs, tokens) { Modes = modes };
        if (_responses.TryGetValue(key, out var previous) && previous == response)
        {
            return;
        }

        _responses[key] = response;
        sink.OnResponse(response, isCompletion);
    }

    /// <summary>Lines of one read, with the header probed from the file start applied first.</summary>
    private sealed class Batch(CommandCodeParser owner) : ILineBatch, IPositionedLineSink
    {
        private readonly List<CommandCodeLine> _items = [];
        private int _malformed;

        public CommandCodeLine? Header { get; set; }

        public int Count => _items.Count;

        public void OnLine(ReadOnlySpan<byte> line) => _items.Add(owner.Extract(line));

        public void OnLine(ReadOnlySpan<byte> line, long offset, int length) => OnLine(line);

        public void OnMalformed() => _malformed++;

        public void ApplyTo(IResponseSink sink)
        {
            if (Header is { } header)
            {
                owner.Apply(in header, sink);
            }

            for (var i = 0; i < _malformed; i++)
            {
                owner.CountMalformed();
            }

            foreach (var item in _items)
            {
                owner.Apply(in item, sink);
            }
        }

        public void Clear()
        {
            Header = null;
            _items.Clear();
            _malformed = 0;
            if (_items.Capacity > 4096)
            {
                _items.Capacity = 4096;
            }
        }
    }
}
