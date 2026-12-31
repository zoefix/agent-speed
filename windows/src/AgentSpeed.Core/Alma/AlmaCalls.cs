using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>
/// The <c>id</c> and <c>type</c> of a database's providers, the only columns read of that table, and which of them are other agents
/// (METRICS 4.25).
/// </summary>
internal sealed class AlmaProviders(IReadOnlyDictionary<string, string?> types)
{
    /// <summary>The Agent Client Protocol, over which Alma hands a chat to another coding agent.</summary>
    private const string OtherAgent = "acp";

    public static AlmaProviders None { get; } = new(new Dictionary<string, string?>());

    /// <summary>
    /// The turns are another agent's, whose own source reads its transcripts. The entries Alma offers itself have ids that end in
    /// <c>-acp</c>, which tells also after the provider was deleted.
    /// </summary>
    public bool IsOtherAgent(string? id) => id is not null
        && (id == OtherAgent || id.EndsWith("-" + OtherAgent, StringComparison.Ordinal) || types.GetValueOrDefault(id) == OtherAgent);

    public string? TypeOf(string? id) => id is null ? null : MinimaxCodePaths.Trimmed(types.GetValueOrDefault(id));
}

/// <summary>The rules of METRICS 4.25 <i>Calls</i> that need no database.</summary>
internal static class AlmaCalls
{
    /// <summary>Stands for the thread in the agent id of a call without one; no agent has it.</summary>
    public const string Background = "background";

    /// <summary>The project of a chat without one; never the thread's title.</summary>
    public const string NoProject = "Alma";

    /// <summary>The order calls completed in; ties by key.</summary>
    public static readonly Comparison<ParsedResponse> InTimeOrder = static (a, b) =>
        a.EndMs != b.EndMs ? a.EndMs.CompareTo(b.EndMs) : string.CompareOrdinal(a.Key, b.Key);

    private const string KeyPrefix = "alma:";
    private const long MaxRequests = 100_000;

    /// <summary>False for a call without a thread, which counts in every total and in no count of agents.</summary>
    public static bool HasAgent(string agentId) => !agentId.EndsWith("#" + Background, StringComparison.Ordinal);

    /// <summary>
    /// <c>&lt;provider id&gt;:&lt;model id&gt;</c>, where a plugin's provider id has three parts of its own; any other value is the model
    /// alone. The model id keeps its further colons.
    /// </summary>
    public static (string? Model, string? ProviderId) Split(string? raw)
    {
        if (MinimaxCodePaths.Trimmed(raw) is not { } value)
        {
            return (null, null);
        }

        var colon = -1;
        for (var parts = value.StartsWith("plugin:", StringComparison.Ordinal) ? 3 : 1; parts > 0; parts--)
        {
            colon = value.IndexOf(':', colon + 1);
            if (colon < 0)
            {
                return (value, null);
            }
        }

        return colon > 0 && colon < value.Length - 1 ? (value[(colon + 1)..], value[..colon]) : (value, null);
    }

    /// <summary>An op's model and provider: a sub-agent's are the bare model id, never split, and the AI SDK's name of the provider.</summary>
    public static (string? Model, string? Provider) ModelOf(AlmaOp op, AlmaProviders providers)
    {
        var type = providers.TypeOf(op.ProviderId);
        return op.IsSubagent ? (MinimaxCodePaths.Trimmed(op.Model), type ?? MinimaxCodePaths.Trimmed(op.ProviderId)) : (Split(op.Model).Model, type);
    }

    /// <summary>
    /// A finished request; null without a valid time or tokens. Only one that called no tool has a start: the interval of the others
    /// holds the run time of their tools.
    /// </summary>
    public static ParsedResponse? Response(AlmaStep step, AlmaOp op, string path, AlmaProviders providers)
    {
        if (step.CreatedMs is not { } end)
        {
            return null;
        }

        long? start = null;
        if (step is { Type: "call_llm", DurationMs: { } duration } && duration > 0)
        {
            start = end < 0 && duration > end - long.MinValue ? long.MinValue : end - duration;
        }

        var (model, provider) = ModelOf(op, providers);
        return Response(step.Id, path + "#" + op.Agent, step.Counts, start, end, model, provider);
    }

    /// <summary>The call of an aux or usage row.</summary>
    public static ParsedResponse? Response(AlmaUsageRow row, string path, AlmaProviders providers)
    {
        var (model, provider) = Split(row.Model);
        return row.TimeMs is { } end
            ? Response(row.Id, path + "#" + (row.Thread ?? Background), row.Counts, null, end, model, providers.TypeOf(provider))
            : null;
    }

    /// <summary>What an op's totals have beyond its step rows, whose others Alma has deleted (METRICS 4.25 <i>History</i>).</summary>
    public static ParsedResponse? DeletedSteps(AlmaOp op, IReadOnlyList<AlmaStep> steps, string path, AlmaProviders providers)
    {
        if (op.StepCount <= steps.Count || op.EndedMs is not { } end)
        {
            return null;
        }

        var held = steps.Aggregate(default(AlmaCounts), (sum, step) => sum.Plus(step.Counts));
        var (model, provider) = ModelOf(op, providers);
        return Response(op.Id, path + "#" + op.Agent, op.Counts.Rest(held), null, end, model, provider,
            Math.Min(op.StepCount - steps.Count, MaxRequests));
    }

    private static ParsedResponse? Response(string id, string agent, AlmaCounts counts, long? start, long end, string? model, string? provider,
        long requests = 1)
    {
        var tokens = Tokens(counts);
        return tokens.Input > 0 || tokens.Output > 0
            ? new ParsedResponse(KeyPrefix + id, SourceKind.Alma, agent, model, start, end, tokens, Provider: provider, RequestCount: requests)
            : null;
    }

    /// <summary>The input includes both caches, except in rows of old versions, where they are added.</summary>
    private static TokenCounts Tokens(AlmaCounts counts)
    {
        var input = counts.Cached + counts.CacheWrite > counts.Input
            ? JsonScan.SaturatingAdd(JsonScan.SaturatingAdd(counts.Input, counts.Cached), counts.CacheWrite)
            : counts.Input;
        var cached = Math.Min(counts.Cached, input);
        return new TokenCounts(input, cached, Math.Min(counts.CacheWrite, input - cached), counts.Output, Math.Min(counts.Reasoning, counts.Output));
    }
}
