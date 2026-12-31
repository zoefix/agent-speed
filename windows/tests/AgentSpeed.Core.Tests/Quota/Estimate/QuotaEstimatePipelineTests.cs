using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Estimate;
using static AgentSpeed.Core.Tests.Quota.Estimate.EstimateFixture;

namespace AgentSpeed.Core.Tests.Quota.Estimate;

/// <summary>The <c>pipeline</c> cases of spec/fixtures/quota-estimate-cases.json: raw inputs to the outputs a port must match.</summary>
public sealed class QuotaEstimatePipelineTests
{
    public static TheoryData<string, int> PipelineCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var group in Root.GetProperty("pipeline").EnumerateObject())
        {
            if (group.Value.ValueKind == JsonValueKind.Array)
            {
                for (var i = 0; i < group.Value.GetArrayLength(); i++)
                {
                    data.Add(group.Name, i);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PipelineCases))]
    public void PipelineCaseMatchesTheReference(string group, int index)
    {
        var c = Root.GetProperty("pipeline").GetProperty(group)[index];
        var label = group + "/" + c.GetProperty("name").GetString();
        var input = c.GetProperty("input");
        var expected = c.GetProperty("expected");
        var actual = Run(input);
        foreach (var output in expected.EnumerateObject())
        {
            Assert.True(actual.ContainsKey(output.Name), label + ": no " + output.Name);
            AssertSame(output.Value, ToElement(actual[output.Name]), label + "." + output.Name);
        }
    }

    [Fact]
    public void ReporterCadence()
    {
        var c = Root.GetProperty("pipeline").GetProperty("cadence");
        var e = c.GetProperty("entry");
        var w = e.GetProperty("window");
        var entry = new QuotaReportEntry(e.GetProperty("account").GetString()!, SourceKind.Codex,
            [.. e.GetProperty("sources").EnumerateArray().Select(s => Source(s.GetString()))],
            null, null, EstimateNames.ParseKind(w.GetProperty("kind").GetString())!.Value, OptionalString(w, "name"), w.GetProperty("minutes").GetInt32(),
            OptionalDouble(e, "usedPercent"), null, OptionalLong(e, "resetsInMs"), 0, false, e.GetProperty("usedMicroUsd").GetInt64(), null, 0,
            new QuotaEntryEstimate(null, null, null, EstimateConfidence.Medium, null, null, 0), [], 8);
        var reporter = new QuotaReportCadence();
        List<QuotaReportEntry> current = [entry];
        var got = new List<string>();
        foreach (var step in c.GetProperty("steps").EnumerateArray())
        {
            if (step.TryGetProperty("newRun", out var newRun) && newRun.GetBoolean())
            {
                reporter.NewRun();
            }

            var change = step.GetProperty("change").GetString();
            if (change == "set")
            {
                current = [.. current, current[0] with { Account = "fedcba9876543210" }];
            }
            else if (change != "none")
            {
                current = [Variant(change!, current[0]), .. current.Skip(1)];
            }

            var quotas = reporter.Step(step.GetProperty("at").GetInt64(), current, !step.TryGetProperty("switch", out var s) || s.GetBoolean(),
                step.TryGetProperty("leaving", out var l) && l.GetBoolean(), !step.TryGetProperty("fits", out var f) || f.GetBoolean());
            got.Add(quotas is null ? "absent" : quotas.Count == 0 ? "[]" : "entries");
        }

        Assert.Equal(c.GetProperty("expected").EnumerateArray().Select(x => x.GetString()), got);
    }

    private static QuotaReportEntry Variant(string change, QuotaReportEntry x) => change switch
    {
        "spend" => x with { UsedMicroUsd = x.UsedMicroUsd + 1 },
        "percent" => x with { UsedPercent = x.UsedPercent + 1 },
        "confidence" => x with
        {
            Estimate = x.Estimate with { Confidence = x.Estimate.Confidence != EstimateConfidence.High ? EstimateConfidence.High : EstimateConfidence.Medium },
        },
        "reset" => x with { ResetsInMs = x.ResetsInMs is not null ? null : 1_000_000, UsedPercent = null },
        _ => throw new InvalidDataException(change),
    };

    [Fact]
    public void EveryGroupIsCovered()
    {
        var groups = Root.GetProperty("pipeline").EnumerateObject().ToDictionary(g => g.Name, g => g.Value);
        Assert.Equal(["cadence", "chains", "classes", "claude", "inference", "keys", "ledger", "live", "loweredCap", "planChange", "report", "store", "tokens"],
            groups.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(6, groups["claude"].GetArrayLength());
        Assert.Equal(4, groups["inference"].GetArrayLength());
        Assert.Equal(6, groups["store"].GetArrayLength());
        Assert.Equal(2, groups["report"].GetArrayLength());
        Assert.Equal(10, groups["tokens"].GetArrayLength());
    }

    /// <summary>
    /// QUOTAS 10.2: Desktop's own account takes the plan its windows show (Ultra without a 5-hour window) in the entries of two
    /// Desktop cases, which carried none before.
    /// </summary>
    [Theory]
    [InlineData("Desktop on another account of the organization")]
    [InlineData("Desktop without CLI values")]
    public void DesktopsOwnAccountWithoutAFiveHourWindowIsUltra(string name)
    {
        var c = Case("claude", name);
        var (model, evaluation) = Evaluate(c.GetProperty("input"));
        var now = c.GetProperty("input").GetProperty("now").GetInt64();
        var entries = evaluation.Entries(now, c.GetProperty("input").GetProperty("origin").GetString()!);
        AssertSame(c.GetProperty("expected").GetProperty("entries"), EntriesJson(entries), name);
        var desktop = Assert.Single(entries, e => e.Source == SourceKind.ClaudeDesktop);
        Assert.Equal(((string?)PlanInference.Ultra, (string?)null, true), (desktop.Plan, desktop.Tier, desktop.PlanInferred));
        Assert.Equal(PlanInferenceRule.Shape, evaluation.InferredPlans[model.AccountOf(SourceKind.ClaudeDesktop, now)!].Rule);
        Assert.All(entries.Where(e => e.Source != SourceKind.ClaudeDesktop), e => Assert.False(e.PlanInferred));
    }

    /// <summary>
    /// QUOTAS 10.2, 10.8: the display data marks an inferred plan, a plan the CLI names stays unmarked, and the inferred plan
    /// never forms a cap class.
    /// </summary>
    [Fact]
    public void TheDisplayMarksAnInferredPlan()
    {
        var week = EstimateNames.WindowId(QuotaWindowKind.SevenDay, null, 10_080);
        QuotaWindowEstimate? Shown(EstimateModel model, EstimateEvaluation evaluation, SourceKind source, string window, long now) =>
            model.AccountOf(source, now) is { } account && evaluation.EntryFor(account, window, now) is { } entry ? QuotaWindowEstimate.From(entry) : null;
        (EstimateModel, EstimateEvaluation, long) Build(string name)
        {
            var input = Case("inference", name).GetProperty("input");
            var (model, evaluation) = Evaluate(input);
            return (model, evaluation, input.GetProperty("now").GetInt64());
        }

        var (ultra, ultraEvaluation, ultraNow) = Build("Desktop without a 5-hour window");
        var shown = Shown(ultra, ultraEvaluation, SourceKind.ClaudeDesktop, week, ultraNow)!;
        Assert.Equal(((string?)PlanInference.Ultra, (string?)null, true), (shown.Plan, shown.Tier, shown.PlanInferred));
        Assert.Equal([PlanInferenceRule.Shape], ultraEvaluation.InferredPlans.Values.Select(p => p.Rule));
        Assert.All(ultraEvaluation.Instances, x => Assert.False(x.Class.IsPlan));

        var (team, teamEvaluation, teamNow) = Build("Desktop of a team organization");
        var plain = Shown(team, teamEvaluation, SourceKind.ClaudeDesktop, week, teamNow)!;
        Assert.Equal(((string?)null, false), (plain.Plan, plain.PlanInferred));
        Assert.Empty(teamEvaluation.InferredPlans);

        var (quarter, quarterEvaluation, quarterNow) = Build("Desktop at a quarter of the CLI's 5-hour cap");
        var own = Shown(quarter, quarterEvaluation, SourceKind.ClaudeDesktop, PlanInference.FiveHour, quarterNow)!;
        Assert.Equal(("claude_max", "default_claude_max_5x", true), (own.Plan, own.Tier, own.PlanInferred));
        var named = Shown(quarter, quarterEvaluation, SourceKind.ClaudeCode, PlanInference.FiveHour, quarterNow)!;
        Assert.Equal(("claude_max", "default_claude_max_20x", false), (named.Plan, named.Tier, named.PlanInferred));
        Assert.DoesNotContain(quarterEvaluation.Estimates.Keys, k => k.Tier == "default_claude_max_5x");
        Assert.Equal(PlanInferenceRule.Ratio, Assert.Single(quarterEvaluation.InferredPlans).Value.Rule);

        var (half, halfEvaluation, halfNow) = Build("Desktop at half the CLI's 5-hour cap");
        Assert.Empty(halfEvaluation.InferredPlans);
        Assert.False(Shown(half, halfEvaluation, SourceKind.ClaudeDesktop, PlanInference.FiveHour, halfNow)!.PlanInferred);
    }

    internal static JsonElement Case(string group, string name) =>
        Root.GetProperty("pipeline").GetProperty(group).EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);

    /// <summary>
    /// Seen 2026-11-11: a service rejected two Codex accounts of one window, which a report could not tell apart. They are two
    /// entries with the same sources and window, told apart by their tags, two identities for the cadence, and ordered by
    /// their tags, so the order follows the service.
    /// </summary>
    [Fact]
    public void TwoCodexAccountsAreTwoTaggedEntriesOrderedByTheirTags()
    {
        var c = Root.GetProperty("pipeline").GetProperty("report").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "two Codex accounts");
        var input = c.GetProperty("input");
        var (model, evaluation) = Evaluate(input);
        var origin = input.GetProperty("origin").GetString()!;
        var now = input.GetProperty("now").GetInt64();
        var entries = evaluation.Entries(now, origin);
        AssertSame(c.GetProperty("expected").GetProperty("entries"), EntriesJson(entries), "entries");
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal([SourceKind.Codex], e.Sources));
        Assert.Single(entries.Select(e => e.WindowId).Distinct());
        Assert.Equal(2, entries.Select(e => e.Account).Distinct().Count());
        var keys = model.ResponseAccounts.OfType<string>().ToHashSet();
        Assert.Equal(2, keys.Count);
        Assert.All(entries, e =>
        {
            Assert.True(AccountKeys.IsKey(e.Account), e.Account);
            Assert.DoesNotContain(e.Account, keys);
        });
        Assert.Equal(keys.Select(k => AccountKeys.ReportTag(origin, k)).Order(StringComparer.Ordinal), entries.Select(e => e.Account));

        // Another service sees other tags for the same accounts, and there the second account's tag sorts first.
        var elsewhere = evaluation.Entries(now, "https://other.example");
        Assert.Empty(elsewhere.Select(e => e.Account).Intersect(entries.Select(e => e.Account)));
        Assert.Equal(elsewhere.Select(e => e.Account).Order(StringComparer.Ordinal), elsewhere.Select(e => e.Account));
        Assert.Equal([40.0, 10.0], entries.Select(e => e.UsedPercent!.Value));
        Assert.Equal([10.0, 40.0], elsewhere.Select(e => e.UsedPercent!.Value));

        Assert.False(QuotaReportCadence.ShouldSend(entries, entries, 0, 1_000, false));
        Assert.False(QuotaReportCadence.ShouldSend([entries[1], entries[0]], entries, 0, 1_000, false));
        Assert.True(QuotaReportCadence.ShouldSend([entries[0]], entries, 0, 1_000, false), "an account leaving the set is a changed set");
    }

    /// <summary>The reference's <c>run</c>: builds the model from the events and writes the requested outputs.</summary>
    internal static Dictionary<string, JsonNode?> Run(JsonElement inp)
    {
        var (model, evaluation) = Evaluate(inp);
        var now = inp.GetProperty("now").GetInt64();
        var want = inp.TryGetProperty("outputs", out var outputs)
            ? outputs.EnumerateArray().Select(o => o.GetString()!).ToHashSet()
            : ["responses", "instances", "estimates", "entries"];
        return Outputs(inp, model, evaluation, now, want);
    }

    /// <summary>The model of a case's events and its evaluation at the case's <c>now</c>.</summary>
    internal static (EstimateModel Model, EstimateEvaluation Evaluation) Evaluate(JsonElement inp)
    {
        var salt = Convert.FromHexString(inp.GetProperty("salt").GetString()!);
        var input = new EstimateInput();
        foreach (var e in inp.GetProperty("events").EnumerateArray())
        {
            Add(input, salt, e);
        }

        input.CodexHomes = AccountHomes([.. inp.GetProperty("events").EnumerateArray()], salt);

        if (inp.TryGetProperty("store", out var store))
        {
            input.Stored = EstimateStore.Parse(store);
        }

        if (inp.TryGetProperty("generatedStore", out var generated))
        {
            input.Stored = EstimateStore.Parse(Encoding.UTF8.GetBytes(GeneratedStore(generated).ToJsonString()));
        }

        var model = EstimateModel.Build(input, salt, inp.GetProperty("install").GetString()!, 8);
        return (model, EstimateEvaluation.Of(model, inp.GetProperty("now").GetInt64()));
    }

    private static Dictionary<string, JsonNode?> Outputs(JsonElement inp, EstimateModel model, EstimateEvaluation evaluation, long now, HashSet<string> want)
    {
        var result = new Dictionary<string, JsonNode?>();
        if (want.Contains("responses"))
        {
            result["responses"] = new JsonArray([.. model.ResponseAccounts.Select(a => (JsonNode?)a)]);
        }

        if (want.Contains("sums"))
        {
            var sums = new JsonArray();
            foreach (var q in inp.GetProperty("sums").EnumerateArray())
            {
                var account = model.ResponseAccounts[q.GetProperty("accountsOf")[0].GetInt32()]!;
                var name = OptionalString(q, "name");
                var a = q.GetProperty("a").GetInt64();
                var b = q.GetProperty("b").GetInt64();
                var outer = model.Ledger.Outer(account, name, a, b);
                sums.Add(new JsonObject
                {
                    ["inner"] = model.Ledger.Inner(account, name, a, b).Cost,
                    ["outer"] = new JsonArray(outer.Cost, outer.Unpriced),
                    ["outerHigh"] = Fnum(model.Ledger.OuterHigh(account, name, a, b)),
                });
            }

            result["sums"] = sums;
        }

        if (want.Contains("instances"))
        {
            var rows = evaluation.Instances
                .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Window, StringComparer.Ordinal).ThenBy(x => x.Instance.R)
                .ThenBy(x => x.Plan ?? "None", StringComparer.Ordinal)
                .Select(x => (JsonNode)new JsonObject
                {
                    ["account"] = x.Account,
                    ["window"] = x.Window,
                    ["plan"] = x.Plan,
                    ["tier"] = x.Tier,
                    ["class"] = new JsonArray([.. x.Class.Parts.Select(p => (JsonNode?)p)]),
                    ["R"] = x.Instance.R,
                    ["S"] = x.Instance.S,
                    ["Shi"] = x.Instance.SHi,
                    ["observations"] = x.Instance.Observations.Count,
                    ["bounds"] = x.Bounds is { } bounds
                        ? new JsonObject { ["lo"] = Fnum(bounds.Lo), ["hi"] = Fnum(bounds.Hi), ["offset"] = bounds.Offset }
                        : null,
                });
            result["instances"] = new JsonArray([.. rows]);
        }

        if (want.Contains("estimates"))
        {
            var estimates = new JsonObject();
            foreach (var (cls, e) in evaluation.Estimates)
            {
                estimates[cls.Key] = new JsonObject
                {
                    ["cap"] = Fnum(e.Cap),
                    ["low"] = Fnum(e.Low),
                    ["high"] = Fnum(e.High),
                    ["confidence"] = CapEstimate.Name(e.Confidence),
                    ["windows"] = e.Windows,
                };
            }

            result["estimates"] = estimates;
        }

        if (want.Contains("plans"))
        {
            var plans = new JsonObject();
            foreach (var (account, p) in evaluation.InferredPlans.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                plans[account] = new JsonObject { ["plan"] = p.Plan, ["tier"] = p.Tier, ["rule"] = PlanInference.Name(p.Rule) };
            }

            result["plans"] = plans;
        }

        if (want.Contains("entries"))
        {
            var tokens = OptionalBool(inp, "tokenUsage") ?? false;
            result["entries"] = JsonNode.Parse(EntriesJson(evaluation.Entries(now, inp.GetProperty("origin").GetString()!), tokens).GetRawText());
        }

        if (want.Contains("store"))
        {
            result["store"] = JsonNode.Parse(StoreJson(evaluation.Store()).GetRawText());
        }

        if (want.Contains("storeCounts"))
        {
            var st = evaluation.Store();
            result["storeCounts"] = new JsonObject { ["observations"] = st.Observations.Count, ["instances"] = st.Instances.Count, ["keys"] = st.Keys.Count };
        }

        return result;
    }

    /// <summary>The account homes of codex-accounts-cases.json: the folder of a file with a <c>home</c>, whose account that names.</summary>
    private static CodexHomeKeys AccountHomes(List<JsonElement> events, byte[] salt) => new(
        [.. events.Where(e => e.TryGetProperty("home", out _)).Select(e => (e.GetProperty("file").GetString()!.Split('/')[0],
            OptionalString(e, "home") is { } id ? AccountKeys.Key(salt, AccountKeys.CodexVendor, id) : null)).Distinct()],
        events.Any(e => OptionalBool(e, "sharedHistory") == true));

    private static void Add(EstimateInput input, byte[] salt, JsonElement e)
    {
        switch (e.GetProperty("type").GetString())
        {
            case "response":
                input.Responses.Add(new EstimateResponse(
                    Source(e.GetProperty("source").GetString()), OptionalString(e, "file"), OptionalLong(e, "startMs"), e.GetProperty("endMs").GetInt64(),
                    e.GetProperty("model").GetString()!, OptionalLong(e, "costMicroUsd"), OptionalLong(e, "tokens") ?? 0, OptionalString(e, "provider"),
                    OptionalString(e, "cloudRoute") is not null, Counts: Counts(e, "counts"), PublicModel: OptionalBool(e, "publicModel") ?? true));
                break;
            case "tokenCount":
                var ts = e.GetProperty("ts").GetInt64();
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(e.GetProperty("rateLimits").GetRawText()));
                reader.Read();
                var limits = CodexRateLimits.Read(ref reader)!;
                var file = e.GetProperty("file").GetString()!;
                input.CodexLines.Add(new CodexTokenLine(file, ts, limits.Windows(ts), limits.PlanType));
                if (OptionalBool(e, "first") == true && OptionalString(e, "creatorId") is { } creator)
                {
                    input.CodexCreators[file] = new CodexCreator(AccountKeys.Key(salt, AccountKeys.CodexVendor, creator), ts);
                }

                break;
            case "codexHomes":
                input.SeveralCodexHomes = e.GetProperty("several").GetBoolean();
                break;
            case "codexAuth":
                input.CodexKeys.Add((e.GetProperty("at").GetInt64(), AccountKeys.Key(salt, AccountKeys.CodexVendor, e.GetProperty("accountId").GetString()!)));
                break;
            case "claudeProfile":
                var org = e.GetProperty("org").GetString()!;
                input.ClaudeProfiles.Add(new ClaudeProfile(e.GetProperty("at").GetInt64(),
                    AccountKeys.Key(salt, AccountKeys.ClaudeVendor, org + ":" + e.GetProperty("account").GetString()),
                    AccountKeys.Key(salt, AccountKeys.DesktopVendor, org), AccountKeys.CleanPlan(OptionalString(e, "orgType")),
                    AccountKeys.CleanPlan(OptionalString(e, "tier"))));
                break;
            case "snapshot":
                var desktopOrg = OptionalString(e, "org");
                input.Snapshots.Add(new EstimateSnapshot(Source(e.GetProperty("source").GetString()), e.GetProperty("observedMs").GetInt64(),
                    [.. e.GetProperty("windows").EnumerateArray().Select(Window)],
                    desktopOrg is null ? null : AccountKeys.Key(salt, AccountKeys.DesktopVendor, desktopOrg)));
                break;
            case var other:
                throw new InvalidDataException(other);
        }
    }

    /// <summary>The reference's <c>generated_store</c>.</summary>
    private static JsonObject GeneratedStore(JsonElement g)
    {
        var t0 = g.GetProperty("t0").GetInt64();
        var account = g.GetProperty("account").GetString();
        var observations = new JsonArray();
        for (var i = 1; i <= g.GetProperty("observations").GetInt32(); i++)
        {
            observations.Add(new JsonObject
            {
                ["account"] = account, ["source"] = "claudeCode", ["kind"] = "sevenDay", ["name"] = null, ["minutes"] = 10080,
                ["t"] = t0 + i * Minute, ["tLo"] = t0 + i * Minute, ["p"] = Math.Round(i / 10.0, 1), ["R"] = t0 + 6 * Day,
                ["plan"] = "claude_max", ["tier"] = null,
            });
        }

        var instances = new JsonArray();
        for (var i = 1; i <= g.GetProperty("instances").GetInt32(); i++)
        {
            instances.Add(new JsonObject
            {
                ["class"] = new JsonArray("plan", "anthropic/claude_max", null, "fiveHour::300"), ["account"] = account,
                ["R"] = t0 - i * 5 * Hour, ["lo"] = 1e8, ["hi"] = 2e8, ["pMax"] = 40.0, ["tLast"] = t0 - i * 5 * Hour - Hour,
            });
        }

        return new JsonObject
        {
            ["version"] = g.GetProperty("version").GetInt32(),
            ["observations"] = observations,
            ["instances"] = instances,
            ["keys"] = new JsonArray(new JsonObject { ["source"] = "claudeCode", ["at"] = t0, ["key"] = account, ["plan"] = "claude_max", ["tier"] = null }),
        };
    }

    [Fact]
    public void TheComparisonCatchesADifference()
    {
        var c = Root.GetProperty("pipeline").GetProperty("report")[0];
        var actual = Run(c.GetProperty("input"))["entries"]!;
        actual[0]!["usedMicroUsd"] = actual[0]!["usedMicroUsd"]!.GetValue<long>() + 1;
        Assert.ThrowsAny<Exception>(() => AssertSame(c.GetProperty("expected").GetProperty("entries"), ToElement(actual), "entries"));
        actual = Run(c.GetProperty("input"))["entries"]!;
        actual[1]!["livePercent"] = actual[1]!["livePercent"]!.GetValue<double>() + 0.1;
        Assert.ThrowsAny<Exception>(() => AssertSame(c.GetProperty("expected").GetProperty("entries"), ToElement(actual), "entries"));
        Assert.Equal(c.GetProperty("expected").GetProperty("entries").GetArrayLength(), Run(c.GetProperty("input"))["entries"]!.AsArray().Count);
    }

    [Fact]
    public void AStoreRoundTripsThroughItsFile()
    {
        var c = Root.GetProperty("pipeline").GetProperty("store")[0];
        var store = EstimateStore.Parse(c.GetProperty("expected").GetProperty("store"))!;
        var again = EstimateStore.Parse(EstimateStore.Serialize(store))!;
        AssertSame(c.GetProperty("expected").GetProperty("store"), StoreJson(again), "round trip");
        Assert.Null(EstimateStore.Parse("{not json"u8));
    }
}
