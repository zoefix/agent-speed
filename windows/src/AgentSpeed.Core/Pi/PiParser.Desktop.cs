using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.Pi;

/// <summary>
/// PI-Desktop's transcripts (METRICS 4.13 <i>PI-Desktop</i>): one main session per file with its sub-agents' rows in it. A row is
/// written when it is complete and keeps its id when it changes; the file is then replaced and read again from its start, where the
/// same keys merge as updates and the actions carry on.
/// </summary>
internal sealed partial class PiParser
{
    /// <summary>The work state of a PI-Desktop transcript, from its header on; null for Pi's own format.</summary>
    private PiDesktopLanes? _lanes;

    private PiDesktopSession _session = PiDesktopSession.None;

    /// <summary>The file is a PI-Desktop transcript (its first line was applied).</summary>
    public bool IsDesktop => _lanes is not null;

    /// <summary>What <c>pi.sqlite</c> says of the session, set by the monitor; it outlives the replaced versions of the file.</summary>
    public PiDesktopSession DesktopSession
    {
        get => _session;
        set
        {
            _session = value;
            ShowSession();
        }
    }

    protected override bool KeepsActions => IsDesktop;

    private void ApplyRow(PiDesktopRow row, IResponseSink sink)
    {
        if (_lanes is not { } lanes)
        {
            ApplyDesktopHeader(row);
            return;
        }

        // A fork is a new file with the fork's time in its header and the original rows' times (copied history).
        if (row.Kind is PiDesktopRowKind.Ignored or PiDesktopRowKind.Header || row.Id is null || row.CreatedMs is not { } at
            || (HeaderMs is { } header && at < header - CopiedHistoryMs))
        {
            return;
        }

        Touch(at);
        Touch(row.EndMs);
        switch (row.Kind)
        {
            case PiDesktopRowKind.Compaction:
                EmitSideCalls(row, sink);
                return;
            case PiDesktopRowKind.User when !row.Nested:
                if (row.Lane.Length == 0)
                {
                    lanes.EndSubagents();
                }

                lanes.Set(row.Lane, AgentPhase.Generating, at);
                break;
            case PiDesktopRowKind.Streaming when !row.Nested:
                lanes.Set(row.Lane, AgentPhase.Generating, at);
                break;
            case PiDesktopRowKind.Assistant:
                ApplyAssistantRow(row, lanes, sink);
                break;
            case PiDesktopRowKind.Tool:
                ApplyToolRow(row, lanes, at, sink);
                break;
        }

        var (phase, since) = lanes.State;
        SetWorkState(phase, since);
    }

    private void ApplyDesktopHeader(PiDesktopRow row)
    {
        _lanes = new PiDesktopLanes();
        _headerSeen = true;
        HeaderMs = row.CreatedMs;
        SetSubagent(false);
        ShowSession();
        MarkChanged();
        if (row.CreatedMs is { } created)
        {
            Touch(created);
        }
    }

    private void ApplyAssistantRow(PiDesktopRow row, PiDesktopLanes lanes, IResponseSink sink)
    {
        var owned = row.Calls.Length == 0;
        foreach (var call in row.Calls)
        {
            if (IsAnotherFiles(call.Key))
            {
                continue;
            }

            owned = true;
            if (!call.HasUsage)
            {
                continue;
            }

            EmitCall(call, row.EndMs, sink);
            if (row.Lane.Length == 0)
            {
                SetModel(call.Model);
            }
        }

        if (!owned || row.Nested)
        {
            return;
        }

        if (row.AsksForTools)
        {
            lanes.Set(row.Lane, AgentPhase.Tools, row.EndMs);
        }
        else
        {
            lanes.End(row.Lane, row.EndMs);
        }
    }

    private void ApplyToolRow(PiDesktopRow row, PiDesktopLanes lanes, long at, IResponseSink sink)
    {
        EmitSideCalls(row, sink);
        if (row.Nested)
        {
            return;
        }

        if (row.Task is { Running: true } running)
        {
            lanes.Set(running.CallId, AgentPhase.Generating, row.EndMs);
        }
        else if (row.Task is { } ended)
        {
            lanes.Settle(ended.CallId, row.EndMs);
        }

        lanes.Set(row.Lane, AgentPhase.Generating, row.EndMs);
        if (row.Action is { } action)
        {
            RecordTools(LineTools.Of(action.Call), at);
            RecordTools(LineTools.Of(action.Outcome), row.EndMs);
        }
    }

    /// <summary>Side usage counts in totals only: it has no times and never sets the agent's model.</summary>
    private void EmitSideCalls(PiDesktopRow row, IResponseSink sink)
    {
        foreach (var call in row.SideCalls)
        {
            if (!IsAnotherFiles(call.Key))
            {
                EmitCall(call, row.EndMs, sink);
            }
        }
    }

    private bool IsAnotherFiles(string key) =>
        Deduper.TryGetOwner(key, out var owner) && !string.Equals(owner, AgentId, StringComparison.Ordinal);

    // providerId is an internal id, so no provider; no row records an effort, so no facts.
    private void EmitCall(in PiDesktopCall call, long endMs, IResponseSink sink)
    {
        var isCompletion = Deduper.TryClaim(call.Key, AgentId, out _);
        var response = new ParsedResponse(call.Key, SourceKind.Pi, AgentId, call.Model, call.StartMs, endMs, call.Tokens) { FirstMs = call.FirstMs };
        if (_responses.TryGetValue(call.Key, out var previous) && previous == response)
        {
            return;
        }

        _responses[call.Key] = response;
        sink.OnResponse(response, isCompletion);
    }

    private void ShowSession()
    {
        if (!IsDesktop)
        {
            return;
        }

        var project = _session.Project ?? PiDesktopPaths.NoProject;
        if (!string.Equals(project, Project, StringComparison.Ordinal))
        {
            Project = project;
            MarkChanged();
        }

        SessionModes = _session.Modes;
    }
}
