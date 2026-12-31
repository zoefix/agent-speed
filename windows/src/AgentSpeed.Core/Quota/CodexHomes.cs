namespace AgentSpeed.Core.Quota;

/// <summary>
/// What the monitor finds out about Codex's homes for its limits and the quota estimate (QUOTAS 3 <i>Several accounts</i>, 10.1). With
/// one home everything works as it did before several could be read.
/// </summary>
/// <param name="Several">
/// Several accounts may be at work: Orca keeps an account home (METRICS 4.2), or more than one Codex root exists.
/// </param>
/// <param name="Names">
/// The further names of linked rollouts, each with the name its file is read under (METRICS 4.2 <i>Same file</i>); empty with one home.
/// </param>
public sealed record CodexHomes(bool Several, IReadOnlyDictionary<string, string> Names)
{
    public static CodexHomes One { get; } = new(false, new Dictionary<string, string>());

    internal bool SameAs(CodexHomes other) => Several == other.Several && Names.Count == other.Names.Count
        && Names.All(name => other.Names.TryGetValue(name.Key, out var used) && string.Equals(used, name.Value, StringComparison.Ordinal));
}
