namespace AgentSpeed.Core.Quota.Estimate;

/// <summary>
/// The chains of QUOTAS 10.1 <i>Codex history</i> (union-find over window instances, by tag): with one home all instances a line names
/// are one account. With several the longest window of a line stands for its account, and longest windows that one shorter window ties
/// together are one account.
/// </summary>
public sealed class CodexChains
{
    private readonly Dictionary<string, string> _parent = new(StringComparer.Ordinal);

    public string Find(string x)
    {
        ArgumentNullException.ThrowIfNull(x);
        _parent.TryAdd(x, x);
        while (!string.Equals(_parent[x], x, StringComparison.Ordinal))
        {
            _parent[x] = _parent[_parent[x]];
            x = _parent[x];
        }

        return x;
    }

    public string Link(IReadOnlyList<string> instances)
    {
        ArgumentNullException.ThrowIfNull(instances);
        var roots = instances.Select(Find).ToList();
        foreach (var r in roots.Skip(1))
        {
            _parent[Find(r)] = Find(roots[0]);
        }

        return Find(roots[0]);
    }

    /// <summary>
    /// With several homes: links the longest windows whose lines name the same shorter one, and that one where it is itself a line's
    /// longest window: the long window was reset while the short one ran. When two of them run at the same time, two accounts began the
    /// short window together, and it links nothing.
    /// </summary>
    internal void LinkLines(IEnumerable<CodexLineWindows> lines)
    {
        var spans = new Dictionary<string, (long Start, long End)>(StringComparer.Ordinal);
        var named = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            spans[line.Own] = line.Span;
            foreach (var tag in line.Tags.Where(tag => tag != line.Own))
            {
                if (!named.TryGetValue(tag, out var owners))
                {
                    named.Add(tag, owners = []);
                }

                if (!owners.Contains(line.Own))
                {
                    owners.Add(line.Own);
                }
            }
        }

        foreach (var (tag, owners) in named)
        {
            if (!owners.Where((a, i) => owners.Skip(i + 1).Any(b => Overlap(spans[a], spans[b]))).Any())
            {
                Link(spans.ContainsKey(tag) ? [.. owners, tag] : owners);
            }
        }
    }

    private static bool Overlap((long Start, long End) a, (long Start, long End) b) =>
        Math.Min(a.End, b.End) - Math.Max(a.Start, b.Start) > EstimateLimits.InstanceJoinMs;
}

/// <summary>A token count line's windows as instances (QUOTAS 10.4).</summary>
/// <param name="Tags">The instance tag of each window.</param>
/// <param name="Own">The tag of the longest one.</param>
/// <param name="Span">When that instance runs: from its first known reset back by its length.</param>
internal readonly record struct CodexLineWindows(string[] Tags, string Own, (long Start, long End) Span);
