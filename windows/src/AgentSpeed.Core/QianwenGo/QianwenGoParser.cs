using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.QianwenGo;

/// <summary>Qianwen Go (METRICS 4.23). One prompt can run many model calls, with parallel tools in between.</summary>
internal sealed class QianwenGoParser : TranscriptParser<QianwenGoLine>
{
    private readonly HashSet<string> _pendingTools = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<(string? Turn, string Response), QianwenGoReasoning> _parts = [];
    private string? _turn;
    private long? _start;

    public QianwenGoParser(string agentId, IDeduper deduper) : base(agentId, deduper, SourceKind.QianwenGo)
    {
        SetSource(SourceKind.QianwenGo);
    }

    public override void Reset()
    {
        base.Reset();
        _pendingTools.Clear();
        _seen.Clear();
        _parts.Clear();
        _turn = null;
        _start = null;
        SetSource(SourceKind.QianwenGo);
    }

    protected override QianwenGoLine Extract(ReadOnlySpan<byte> line) => QianwenGoLine.Read(line);

    public override void Apply(in QianwenGoLine line, IResponseSink sink)
    {
        if (line.Kind == EventKind.Malformed)
        {
            CountMalformed();
            return;
        }

        if (line.Kind == EventKind.Ignore)
        {
            return;
        }

        var time = line.Time;
        Touch(time);
        switch (line.Kind)
        {
            case EventKind.Session:
                SetProjectFromCwd(line.Cwd);
                SetModel(line.Model is "default" ? null : line.Model);
                Modes = ExecutionModes.Of(ExecutionModeNative.Effort(line.Effort, ExecutionModeEvidence.Selected,
                    ExecutionModeScope.Session));
                break;
            case EventKind.Start:
                _parts.Clear();
                _turn = line.Turn;
                _pendingTools.Clear();
                SetModel(line.Model is "default" ? null : line.Model);
                _start = time;
                SetPhase(AgentPhase.Generating, time, time);
                break;
            case EventKind.Reasoning:
            case EventKind.Message:
                AddPart(in line);
                break;
            case EventKind.Tool when line.Call is { } call:
                // Original tool-call items precede their provider usage. Approval updates repeat the same call.
                if (_pendingTools.Add(call.Id))
                {
                    AddPart(in line);
                    RecordTools(LineTools.Of(call), time);
                }

                break;
            case EventKind.Usage:
                ApplyUsage(in line, sink);
                break;
            case EventKind.Result when line.Result is { } result:
                RecordTools(LineTools.Of(result), time);
                if (_pendingTools.Remove(result.Id) && _pendingTools.Count == 0)
                {
                    _turn = line.Turn;
                    _start = time;
                    SetPhase(AgentPhase.Generating, time, time);
                }

                break;
            case EventKind.End when _turn is null || line.Turn == _turn:
                _parts.Clear();
                _turn = null;
                _start = null;
                _pendingTools.Clear();
                SetPhase(AgentPhase.Idle, time, null);
                break;
        }
    }

    private void AddPart(in QianwenGoLine line)
    {
        if (line.Weight <= 0 || line.ResponseId is not { } id || _seen.Contains(id))
        {
            return;
        }

        var key = (line.Turn, id);
        if (!_parts.TryGetValue(key, out var parts))
        {
            _parts.Add(key, parts = new QianwenGoReasoning());
        }

        parts.Add(in line);
    }

    private void ApplyUsage(in QianwenGoLine line, IResponseSink sink)
    {
        if (line.ResponseId is not { } id || !_seen.Add(id))
        {
            return;
        }

        _parts.Remove((line.Turn, id), out var parts);
        var key = "qianwenGo:" + id;
        var completion = Deduper.TryClaim(key, AgentId, out var owner);
        if (!completion && owner != AgentId)
        {
            return;
        }

        // createdAt and finishedAt on a usage item are both completion times. If a tail read missed
        // the preceding boundary, retain the tokens with no elapsed time instead of making up a speed.
        var start = line.Turn == _turn && _start < line.Time ? _start : null;
        _start = null;
        _turn = line.Turn;
        SetModel(line.Model);
        if (line.Tokens.Total > 0)
        {
            var output = line.Tokens.Output;
            var reasoning = line.ReasoningTokens is { } count ? Math.Min(count, output) : parts?.Estimate(output) ?? 0;
            var tokens = line.Tokens with { Reasoning = reasoning };
            sink.OnResponse(new ParsedResponse(key, Source, AgentId, line.Model ?? Model, start, line.Time, tokens)
            {
                EstimatedReasoning = reasoning > 0 && line.ReasoningTokens is null,
                FirstMs = start is { } from && line.Latency is { } latency && latency <= line.Time - from ? from + latency : null,
                Modes = Modes,
            }, completion);
        }

        SetPhase(line.HasTools || _pendingTools.Count > 0 ? AgentPhase.Tools : AgentPhase.Idle, line.Time, null);
    }
}
