namespace AgentSpeed.Core.Quota.Estimate;

public sealed partial class EstimateModel
{
    /// <summary>
    /// Whose a shown line is, by its longest window (QUOTAS 3): the newest line of each account in each instance on this computer (host
    /// null), while Codex has several homes, and the hosts' lines.
    /// </summary>
    private readonly List<(string? Host, QuotaWindow Longest, long Ts, string Account)> _codexWindows = [];

    /// <summary>A token count line with its windows that have a reset, their instances, its account, plan and <c>tLo</c>.</summary>
    private sealed class CodexLineState(CodexTokenLine raw, List<QuotaWindow> windows)
    {
        public CodexTokenLine Raw { get; } = raw;

        public List<QuotaWindow> Windows { get; } = windows;

        public QuotaWindow Longest { get; } = CodexTokenLine.Longest(windows);

        public CodexLineWindows Instances { get; set; }

        public long TLo { get; set; } = raw.Ts;

        public string Account { get; set; } = "";

        public string? Plan { get; set; }
    }

    /// <summary>
    /// The account Codex spends on now (QUOTAS 10.1), on this computer (<paramref name="host"/> null) or a host. With several homes, and on
    /// a host, it is that of the line <paramref name="shown"/> comes from, found by its longest window, since the build may not have read
    /// that line yet; else, or when no line has that window, the newest line's here and the one in force on a host.
    /// </summary>
    public string? CodexAccountOf(string? host, QuotaSnapshot? shown, long atMs)
    {
        if (shown is { HasWindows: true })
        {
            var longest = CodexTokenLine.Longest(shown.Windows);
            var same = _codexWindows.Where(w => w.Host == host && CodexTokenLine.SameWindow(w.Longest, longest))
                .OrderByDescending(w => w.Ts == shown.ObservedMs).ThenByDescending(w => w.Ts).Select(w => w.Account).FirstOrDefault();
            if (same is not null)
            {
                return same;
            }
        }

        return host is null ? CodexAccount : HostAccountOf(host, SourceKind.Codex, atMs);
    }

    /// <summary>
    /// QUOTAS 10.1 Codex history: each line takes the response it follows (same file, at most 5 s after its end); the chain of its
    /// windows, with several homes of its longest one, is its account; a null plan takes the account's nearest earlier plan, else its
    /// first later.
    /// </summary>
    private List<CodexLineState> ResolveCodex(out int[] lineOf)
    {
        var responses = _input.Responses;
        lineOf = new int[responses.Count];
        Array.Fill(lineOf, -1);
        var lines = new List<CodexLineState>();
        foreach (var raw in _input.CodexLines.OrderBy(l => l.File, StringComparer.Ordinal).ThenBy(l => l.Ts))
        {
            var windows = raw.Windows.Where(w => w.ResetsAtMs is { } r && r != 0 && w.Minutes is not null).ToList();
            if (windows.Count > 0)
            {
                lines.Add(new CodexLineState(raw, windows));
            }
        }

        var clusters = new Dictionary<string, SortedSet<long>>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            foreach (var w in line.Windows)
            {
                var id = EstimateNames.WindowId(w);
                if (!clusters.TryGetValue(id, out var set))
                {
                    set = [];
                    clusters.Add(id, set);
                }

                set.Add(w.ResetsAtMs!.Value);
            }
        }

        var instanceOf = new Dictionary<(string Window, long R), (string Tag, long First)>();
        foreach (var (id, resets) in clusters)
        {
            long? first = null;
            foreach (var r in resets)
            {
                if (first is null || r - first > EstimateLimits.InstanceJoinMs)
                {
                    first = r;
                }

                instanceOf[(id, r)] = (id + "@" + first.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), first.Value);
            }
        }

        (string Tag, long First) Instance(QuotaWindow w) => instanceOf[(EstimateNames.WindowId(w), w.ResetsAtMs!.Value)];
        foreach (var line in lines)
        {
            var (own, end) = Instance(line.Longest);
            line.Instances = new CodexLineWindows([.. line.Windows.Select(w => Instance(w).Tag)], own,
                (end - line.Longest.Minutes!.Value * EstimateLimits.Minute, end));
        }

        var chains = new CodexChains();
        if (_input.SeveralCodexHomes)
        {
            chains.LinkLines(lines.Select(l => l.Instances));
        }
        else
        {
            lines.ForEach(l => chains.Link(l.Instances.Tags));
        }

        MatchResponses(lines, lineOf);
        AssignAccounts(lines, chains);
        AssignPlans(lines);
        CodexAccount = lines.Count > 0 ? lines.OrderBy(l => l.Raw.Ts).Last().Account : null;
        if (_input.SeveralCodexHomes)
        {
            _codexWindows.AddRange(lines.GroupBy(l => (l.Instances.Own, l.Account)).Select(l => l.MaxBy(x => x.Raw.Ts)!)
                .Select(l => ((string?)null, l.Longest, l.Raw.Ts, l.Account)));
        }

        return lines;
    }

    private void MatchResponses(List<CodexLineState> lines, int[] lineOf)
    {
        var responses = _input.Responses;
        var byFile = new Dictionary<string, (int[] Indices, long[] Ends)>(StringComparer.Ordinal);
        foreach (var group in Enumerable.Range(0, responses.Count)
                     .Where(i => responses[i].Source == SourceKind.Codex && responses[i].Host is null && responses[i].File is not null)
                     .GroupBy(i => responses[i].File!, StringComparer.Ordinal))
        {
            var indices = group.OrderBy(i => responses[i].EndMs).ToArray();
            byFile.Add(group.Key, (indices, indices.Select(i => responses[i].EndMs).ToArray()));
        }

        var used = new HashSet<int>();
        for (var l = 0; l < lines.Count; l++)
        {
            var line = lines[l];
            if (!byFile.TryGetValue(line.Raw.File, out var file))
            {
                continue;
            }

            var ts = line.Raw.Ts;
            for (var j = EstimateMath.BisectLeft(file.Ends, ts - EstimateLimits.LineMatchMs); j < file.Ends.Length && file.Ends[j] <= ts; j++)
            {
                var i = file.Indices[j];
                if (used.Add(i))
                {
                    lineOf[i] = l;
                    line.TLo = Math.Min(ts, responses[i].StartMs is { } start and not 0 ? start : ts);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The key of each chain (QUOTAS 10.1 <i>Keys</i>): the creator of a rollout that began in it, else the sign-in at its newest line
    /// that has one, else its own smallest instance tag that no other chain's lines name. Of two creators, accounts whose windows began
    /// together, a line takes its own rollout's, else the newest. With one home only the default sign-in and the own tag count.
    /// </summary>
    private void AssignAccounts(List<CodexLineState> lines, CodexChains chains)
    {
        var signIns = Timeline(SourceKind.Codex);
        var homes = _input.SeveralCodexHomes ? _input.CodexHomes : CodexHomeKeys.None;
        var creatorOf = _input.SeveralCodexHomes ? _input.CodexCreators : [];
        var homeOf = lines.Select(l => l.Raw.File).Distinct(StringComparer.Ordinal)
            .ToDictionary(file => file, file => (Known: homes.TryGet(file, out var key), Key: key), StringComparer.Ordinal);
        var creators = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        var signedIn = new Dictionary<string, string>(StringComparer.Ordinal);
        var chainsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var line in lines.OrderBy(l => l.Raw.Ts))
        {
            var (chain, ts) = (chains.Find(line.Instances.Own), line.Raw.Ts);
            if (creatorOf.TryGetValue(line.Raw.File, out var creator) && creator.FirstMs == ts)
            {
                if (!creators.TryGetValue(chain, out var made))
                {
                    creators.Add(chain, made = new Dictionary<string, long>(StringComparer.Ordinal));
                }

                made[creator.Key] = ts;
            }

            var home = homeOf[line.Raw.File];
            if (home.Known)
            {
                if (home.Key is { } key)
                {
                    signedIn[chain] = key;
                }
            }
            else if (!homes.SharesHistory && signIns.Count > 0 && ts >= signIns[0].At && KeyTimeline.InForce(signIns, ts) is { } signIn)
            {
                signedIn[chain] = signIn.Key;
            }

            foreach (var tag in line.Instances.Tags)
            {
                if (!chainsOf.TryGetValue(tag, out var naming))
                {
                    chainsOf.Add(tag, naming = new HashSet<string>(StringComparer.Ordinal));
                }

                naming.Add(chain);
            }
        }

        var tagOf = chainsOf.SelectMany(t => t.Value.Select(chain => (Chain: chain, Tag: t.Key, Shared: t.Value.Count > 1)))
            .GroupBy(t => t.Chain, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(t => t.Shared).ThenBy(t => t.Tag, StringComparer.Ordinal).First().Tag, StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var chain = chains.Find(line.Instances.Own);
            line.Account = creators.TryGetValue(chain, out var made)
                ? creatorOf.TryGetValue(line.Raw.File, out var own) && made.ContainsKey(own.Key)
                    ? own.Key
                    : made.OrderByDescending(m => m.Value).ThenBy(m => m.Key, StringComparer.Ordinal).First().Key
                : signedIn.GetValueOrDefault(chain) ?? AccountKeys.Key(_salt, AccountKeys.CodexChainVendor, tagOf[chain]);
        }
    }

    private static void AssignPlans(List<CodexLineState> lines)
    {
        var plans = new Dictionary<string, List<(long Ts, string Plan)>>(StringComparer.Ordinal);
        foreach (var line in lines.OrderBy(l => l.Raw.Ts))
        {
            line.Plan = AccountKeys.CleanPlan(line.Raw.PlanType);
            if (line.Plan is { } plan)
            {
                if (!plans.TryGetValue(line.Account, out var list))
                {
                    list = [];
                    plans.Add(line.Account, list);
                }

                list.Add((line.Raw.Ts, plan));
            }
        }

        foreach (var line in lines)
        {
            if (line.Plan is not null || !plans.TryGetValue(line.Account, out var known))
            {
                continue;
            }

            string? before = null;
            foreach (var (ts, plan) in known)
            {
                if (ts <= line.Raw.Ts)
                {
                    before = plan;
                }
            }

            line.Plan = before ?? known[0].Plan;
        }
    }
}
