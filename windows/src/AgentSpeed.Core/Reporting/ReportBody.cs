using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Quota.Estimate;
using AgentSpeed.Core.Traffic;

namespace AgentSpeed.Core.Reporting;

/// <summary><c>client</c> of every body (REPORTING 6.3).</summary>
public sealed record ReportClientInfo
{
    public ReportClientInfo(string version, string platform, int osMajor)
    {
        Version = IsVersion(version) ? version : "0.0.0";
        Platform = platform;
        OsMajor = Math.Clamp(osMajor, 10, 99);
    }

    public string Version { get; }

    public string Platform { get; }

    public int OsMajor { get; }

    /// <summary>This computer: the app version and Windows 10 or 11 (11 for build 22000 and later).</summary>
    public static ReportClientInfo Windows(string version) =>
        new(version, "Windows", Environment.OSVersion.Version.Build >= 22000 ? 11 : 10);

    /// <summary><c>AgentSpeed/&lt;version&gt; (Windows)</c> (REPORTING 2.3).</summary>
    public string UserAgent => $"AgentSpeed/{Version} ({Platform})";

    public ReportJson Json => ReportJson.Object(
        ("app", ReportJson.Of("AgentSpeed")), ("version", ReportJson.Of(Version)), ("platform", ReportJson.Of(Platform)),
        ("osMajor", ReportJson.Of(OsMajor)));

    /// <summary><c>MAJOR.MINOR.PATCH[-PRERELEASE]</c>, at most 32 characters.</summary>
    public static bool IsVersion(string text)
    {
        if (text.Length > 32)
        {
            return false;
        }

        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? text : text[..dash];
        var numbers = core.Split('.');
        if (numbers.Length != 3 || numbers.Any(n => n.Length == 0 || !n.All(char.IsAsciiDigit)))
        {
            return false;
        }

        if (dash < 0)
        {
            return true;
        }

        var pre = text[(dash + 1)..];
        return pre.Length > 0 && pre.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
    }
}

/// <summary>Who and when a report is (REPORTING 6.3).</summary>
/// <param name="SentAtMs">Unix ms of the build on the corrected clock (METRICS 11.6).</param>
public sealed record ReportEnvelope(
    ReportClientInfo Client,
    string DeviceId,
    string Username,
    string RunId,
    int Seq,
    long SentAtMs,
    long WindowMs,
    ReportActivity Activity,
    int TitleLevel);

/// <summary>What a report may contain and how large it may be (REPORTING 3.2, 6.1, 6.8).</summary>
/// <param name="Sections">The optional sections both the service lists and the user's switches allow.</param>
public sealed record ReportOptions(
    IReadOnlySet<ReportSection> Sections,
    int MaxModels = 16,
    int BodyLimit = 16_384,
    SpeedMetric Metric = SpeedMetric.Output,
    double Redline = 2000,
    int PriceVersion = 1)
{
    public ReportExtensions Extensions { get; init; } = new();

    /// <summary>A WebSocket body (METRICS 11.9): it ends with <c>realtime</c> and its message must fit too; null for HTTP.</summary>
    public ReportStreamBody? Stream { get; init; }

    /// <summary>The size rule dropped <c>models</c> from this report (METRICS 11.10, Size): the top-level score object stays.</summary>
    public bool ModelsDroppedForSize { get; init; }

    /// <summary>
    /// The <c>quotas</c> this report carries (REPORTING-EXTENSIONS 11.2, 11.3), only while the service advertises
    /// <c>quotaEstimate</c>; null leaves the member out ("no change"), <c>[]</c> says there are none.
    /// </summary>
    public IReadOnlyList<QuotaReportEntry>? Quotas { get; init; }

    /// <summary>The report carries the <c>quotas</c> member.</summary>
    public bool CarriesQuotas => Quotas is not null && Extensions.QuotaEstimate;

    /// <summary>Its entries carry <c>tokenUsage</c> (REPORTING-EXTENSIONS 12): the service advertises <c>quotaTokenUsage</c> too.</summary>
    public bool CarriesTokenUsage => CarriesQuotas && Extensions.QuotaTokenUsage;

    /// <summary>The report carries <c>models</c> by consent: the service lists it, <c>maxModels</c> ≥ 1 and the user's switch is on.</summary>
    private bool ModelsShared => MaxModels >= 1 && (ModelsDroppedForSize || Sections.Contains(ReportSection.Models));

    /// <summary>
    /// The score extension the report carries (METRICS 11.10, Active and Legacy): <c>perfScore</c> when the service
    /// advertises it, else the retired <c>taskScore</c> with the thinking speed only, and only with <c>models</c> by consent.
    /// </summary>
    public ReportScoreExtension ScoreExtension => !ModelsShared ? ReportScoreExtension.None
        : Extensions.PerfScore ? ReportScoreExtension.Perf
        : Extensions.TaskScore ? ReportScoreExtension.LegacyTask
        : ReportScoreExtension.None;

    /// <summary>The performance score extension is active (METRICS 11.10, Active).</summary>
    public bool PerfScoreActive => ScoreExtension == ReportScoreExtension.Perf;
}

/// <param name="ObservationAgeMs">The window's observation age at build, or null when the window had no new data.</param>
/// <param name="MaxMessageBytes">The connection's <c>maxMessageBytes</c>, which the whole <c>report</c> message stays within.</param>
public sealed record ReportStreamBody(long? ObservationAgeMs, int MaxMessageBytes);

/// <summary>The report body of REPORTING 6 from a window, the tick's values and the options (METRICS 11.2, 11.7).</summary>
public static class ReportBody
{
    public const double MaxTokS = 1e9;
    public const int MaxCount = 100_000;
    public const long MaxWindowMs = 900_000;

    private static readonly SourceKind[] SourceOrder = Enum.GetValues<SourceKind>();

    /// <summary>
    /// The body as sent: within the body limit, dropping the entries' <c>tokenUsage</c> first (REPORTING-EXTENSIONS 12), then
    /// <c>quotas</c> (11.3), then the per-model breakdowns, <c>models</c> and <c>sources</c> when it would not fit.
    /// </summary>
    public static byte[] Data(ReportEnvelope envelope, ReportWindowContent content, ReportSample sample, ReportOptions options) =>
        Fitted(envelope, content, sample, options).Data;

    /// <summary>The document and its bytes after the size rule (REPORTING 6.8).</summary>
    public static (ReportJson Json, byte[] Data) Fitted(ReportEnvelope envelope, ReportWindowContent content, ReportSample sample, ReportOptions options)
    {
        var document = Json(envelope, content, sample, options);
        var data = document.ToCompactBytes();
        if (!Fits(data, options) && options.CarriesTokenUsage)
        {
            options = options with { Extensions = options.Extensions with { QuotaTokenUsage = false } };
            document = Json(envelope, content, sample, options);
            data = document.ToCompactBytes();
        }

        if (!Fits(data, options) && options.CarriesQuotas)
        {
            options = options with { Quotas = null };
            document = Json(envelope, content, sample, options);
            data = document.ToCompactBytes();
        }

        if (!Fits(data, options) && (options.Extensions.ExecutionModes || options.Extensions.ModelHarnessRequests))
        {
            options = options with { Extensions = options.Extensions with { ExecutionModes = false, ModelHarnessRequests = false } };
            document = Json(envelope, content, sample, options);
            data = document.ToCompactBytes();
        }
        foreach (var section in new[] { ReportSection.Models, ReportSection.Sources })
        {
            if (Fits(data, options))
            {
                break;
            }

            options = options with
            {
                Sections = options.Sections.Where(s => s != section).ToHashSet(),
                ModelsDroppedForSize = options.ModelsDroppedForSize || (section == ReportSection.Models && options.Sections.Contains(section)),
            };
            document = Json(envelope, content, sample, options);
            data = document.ToCompactBytes();
        }

        return (document, data);
    }

    /// <summary>Within the body limit and, for a WebSocket body, its message within <c>maxMessageBytes</c>.</summary>
    public static bool Fits(byte[] data, ReportOptions options) =>
        data.Length <= options.BodyLimit && (options.Stream is not { } stream || ReportWebSocketProtocol.MessageBytes(data) <= stream.MaxMessageBytes);

    public static ReportJson Json(ReportEnvelope envelope, ReportWindowContent content, ReportSample sample, ReportOptions options)
    {
        var total = content.Usage.Total;
        var agents = default(ReportAgentCounts);
        foreach (var counts in sample.Facts.Agents.Values)
        {
            agents += counts;
        }

        var value = sample.Value(options.Metric);
        var members = new List<(string, ReportJson)>
        {
            ("schema", ReportJson.Of(1)),
            ("client", envelope.Client.Json),
            ("deviceId", ReportJson.Of(envelope.DeviceId)),
            ("username", ReportJson.Of(envelope.Username)),
            ("run", ReportJson.Object(("id", ReportJson.Of(envelope.RunId)), ("seq", ReportJson.Of(envelope.Seq)))),
            ("sentAt", ReportJson.Of(ReportInstant.Format(envelope.SentAtMs))),
            ("windowMs", ReportJson.Of(Math.Clamp(envelope.WindowMs, 0, MaxWindowMs))),
            ("activity", ReportJson.Of(ActivityName(envelope.Activity))),
            ("live", ReportJson.Object(
                ("outputTokS", TokS(sample.Live.Output)), ("totalTokS", TokS(sample.Live.Total)),
                ("estimatedShare", Share(sample.EstimatedShare)), ("agents", Counts(agents)))),
            ("peak", ReportJson.Object(("outputTokS", TokS(content.Peak.Output)), ("totalTokS", TokS(content.Peak.Total)))),
            ("delta", Delta(total)),
            ("title", ReportJson.Object(
                ("level", ReportJson.Of(Math.Clamp(envelope.TitleLevel, 0, ReportTitleTracker.MaxLevel))),
                ("metric", ReportJson.Of(options.Metric == SpeedMetric.Total ? "total" : "output")),
                ("redline", ReportJson.Decimal(options.Redline, 1)),
                ("heat", Share(ReportTitleTracker.Heat(value, options.Redline))))),
        };
        var sections = options.Sections;
        if (sections.Contains(ReportSection.Cost))
        {
            members.Add(("cost", ReportJson.Object(
                ("liveMicroUsdPerSecond", PerSecond(sample.LiveCost.MicroUsdPerSecond)),
                ("peakMicroUsdPerSecond", PerSecond(Math.Max(content.PeakCost, sample.LiveCost.MicroUsdPerSecond))),
                ("knownShare", Share(sample.LiveCost.KnownShare(sample.Live.Output))),
                ("deltaMicroUsd", ReportJson.Of(total.CostMicroUsd)),
                ("unpricedRequests", ReportJson.Of(total.UnpricedRequests)),
                ("priceVersion", ReportJson.Of(Math.Max(1, options.PriceVersion))))));
        }

        if (sections.Contains(ReportSection.Traffic))
        {
            var bytes = TrafficBytes.Zero;
            foreach (var b in content.AgentBytes.Values)
            {
                bytes += b;
            }

            members.Add(("traffic", Traffic(sample.Traffic, content.PeakRate, bytes)));
        }

        if (sections.Contains(ReportSection.Sources))
        {
            members.Add(("sources", ReportJson.Array(SourceEntries(content, sample, sections))));
        }

        var scores = options.ScoreExtension;
        if (sections.Contains(ReportSection.Models) && options.MaxModels > 0)
        {
            members.Add(("models", ReportJson.Array(ModelEntries(content, sample, options.MaxModels, sections.Contains(ReportSection.Cost),
                options.Extensions, scores))));
        }

        if (scores == ReportScoreExtension.Perf)
        {
            members.Add(("perfScore", sample.Facts.Perf.Top.Json));
        }
        else if (scores == ReportScoreExtension.LegacyTask)
        {
            members.Add(("taskScore", ReportPerfValue.Legacy(sample.Facts.Perf.Thinking).Json));
        }

        if (options is { Quotas: { } quotas, Extensions.QuotaEstimate: true })
        {
            members.Add(("quotas", ReportQuotas.Json([.. quotas.Take(EstimateLimits.MaxEntries)], options.Extensions.QuotaTokenUsage)));
        }

        if (options.Stream is { } stream)
        {
            var mixed = sections.Contains(ReportSection.Traffic) && sample.Traffic.Status == ReportTrafficStatus.Ok;
            members.Add(("realtime", ReportWebSocketProtocol.Realtime(mixed, envelope.SentAtMs, stream.ObservationAgeMs)));
        }

        return ReportJson.Object(members);
    }

    public static string ActivityName(ReportActivity activity) => activity switch
    {
        ReportActivity.Active => "active",
        ReportActivity.Idle => "idle",
        _ => "leaving",
    };

    public static string SourceId(SourceKind kind) => kind switch
    {
        SourceKind.Codex => "codex",
        SourceKind.ClaudeCode => "claudeCode",
        SourceKind.ClaudeDesktop => "claudeDesktop",
        SourceKind.DeepSeek => "deepseek",
        SourceKind.OpenCode => "opencode",
        SourceKind.Gemini => "gemini",
        SourceKind.Omp => "omp",
        SourceKind.Antigravity => "antigravity",
        SourceKind.WorkBuddy => "workbuddy",
        SourceKind.WorkBuddyAi => "workbuddyAi",
        SourceKind.ZCode => "zcode",
        SourceKind.Kimi => "kimi",
        SourceKind.GrokBuild => "grokBuild",
        SourceKind.Pi => "pi",
        SourceKind.OpenClaw => "openclaw",
        SourceKind.Hermes => "hermes",
        SourceKind.Droid => "droid",
        SourceKind.Devin => "devin",
        SourceKind.Qoder => "qoder",
        SourceKind.QoderCli => "qoderCli",
        SourceKind.CodeBuddyCode => "codebuddyCode",
        SourceKind.OpenBitFun => "openbitfun",
        SourceKind.CommandCode => "commandCode",
        SourceKind.QianwenGo => "qianwenGo",
        SourceKind.MinimaxCode => "minimaxCode",
        SourceKind.Alma => "alma",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static ReportJson Traffic(ReportTrafficSample traffic, TrafficRate? peak, TrafficBytes bytes)
    {
        if (traffic.Status != ReportTrafficStatus.Ok)
        {
            return ReportJson.Object(("status", ReportJson.Of(traffic.Status == ReportTrafficStatus.Off ? "off" : "unavailable")));
        }

        var rate = traffic.Rate;
        TrafficRate? top = (peak, rate) switch
        {
            ({ } p, { } r) => new TrafficRate(Math.Max(p.Rx, r.Rx), Math.Max(p.Tx, r.Tx)),
            _ => peak ?? rate,
        };
        return ReportJson.Object(
            ("status", ReportJson.Of("ok")),
            ("includesTools", ReportJson.Of(traffic.IncludesTools)),
            ("rxBytesPerSecond", ReportJson.OfOptional(rate is { } r1 ? BytesPerSecond(r1.Rx) : null)),
            ("txBytesPerSecond", ReportJson.OfOptional(rate is { } r2 ? BytesPerSecond(r2.Tx) : null)),
            ("peakRxBytesPerSecond", ReportJson.OfOptional(top is { } t1 ? BytesPerSecond(t1.Rx) : null)),
            ("peakTxBytesPerSecond", ReportJson.OfOptional(top is { } t2 ? BytesPerSecond(t2.Tx) : null)),
            ("rxBytes", ReportJson.Of(Math.Max(0, bytes.Rx))),
            ("txBytes", ReportJson.Of(Math.Max(0, bytes.Tx))));
    }

    /// <summary>One entry per source with activity in the window, in source order (REPORTING 6.6.3, METRICS 11.7).</summary>
    private static List<ReportJson> SourceEntries(ReportWindowContent content, ReportSample sample, IReadOnlySet<ReportSection> sections)
    {
        var usage = new Dictionary<SourceKind, ReportUsage>();
        foreach (var (key, value) in content.Usage.ByModel)
        {
            usage[key.Source] = usage.GetValueOrDefault(key.Source) + value;
        }

        var withCost = sections.Contains(ReportSection.Cost);
        var trafficOk = sections.Contains(ReportSection.Traffic) && sample.Traffic.Status == ReportTrafficStatus.Ok;
        var entries = new List<ReportJson>();
        foreach (var kind in SourceOrder)
        {
            var source = sample.Sources.GetValueOrDefault(kind);
            var agents = sample.Facts.Agents.GetValueOrDefault(kind);
            var delta = usage.GetValueOrDefault(kind);
            var bytes = content.AgentBytes.GetValueOrDefault(kind);
            TrafficRate? rate = trafficOk
                ? sample.Traffic.SourceRates.TryGetValue(kind, out var own) ? own : sample.Traffic.Rate is null ? null : TrafficRate.Zero
                : null;
            var values = new List<double>
            {
                ReportJson.Round(source.Live.Output, 1), ReportJson.Round(source.Live.Total, 1), agents.Generating, agents.Tools,
                delta.Requests, delta.Output, delta.Input, delta.CachedInput, delta.CacheWriteInput, delta.Reasoning,
                delta.MeasuredOutput, delta.MeasuredMs,
            };
            if (withCost)
            {
                values.AddRange([ReportJson.Round(source.LiveCost.MicroUsdPerSecond, 0), delta.CostMicroUsd, delta.UnpricedRequests]);
            }

            if (trafficOk)
            {
                values.AddRange([ReportJson.Round(rate?.Rx ?? 0, 0), ReportJson.Round(rate?.Tx ?? 0, 0), bytes.Rx, bytes.Tx]);
            }

            if (!values.Any(v => v > 0))
            {
                continue;
            }

            var estimated = source.Live.Output > 0 ? source.LiveEstimated.Output / source.Live.Output : 0;
            var members = new List<(string, ReportJson)>
            {
                ("source", ReportJson.Of(SourceId(kind))),
                ("live", ReportJson.Object(
                    ("outputTokS", TokS(source.Live.Output)), ("totalTokS", TokS(source.Live.Total)), ("estimatedShare", Share(estimated)))),
                ("agents", Counts(agents)),
                ("delta", Delta(delta)),
            };
            if (withCost)
            {
                members.Add(("cost", ReportJson.Object(
                    ("liveMicroUsdPerSecond", PerSecond(source.LiveCost.MicroUsdPerSecond)),
                    ("knownShare", Share(source.LiveCost.KnownShare(source.Live.Output))),
                    ("deltaMicroUsd", ReportJson.Of(delta.CostMicroUsd)),
                    ("unpricedRequests", ReportJson.Of(delta.UnpricedRequests)))));
            }

            if (trafficOk)
            {
                members.Add(("traffic", ReportJson.Object(
                    ("rxBytesPerSecond", ReportJson.OfOptional(rate is { } a ? BytesPerSecond(a.Rx) : null)),
                    ("txBytesPerSecond", ReportJson.OfOptional(rate is { } b ? BytesPerSecond(b.Tx) : null)),
                    ("rxBytes", ReportJson.Of(bytes.Rx)), ("txBytes", ReportJson.Of(bytes.Tx)))));
            }

            entries.Add(ReportJson.Object(members));
        }

        return entries;
    }

    /// <summary>
    /// One entry per model with any increment in the window (a late price included) or a generating agent, by output then
    /// id, <c>other</c> last (REPORTING 6.6.4, METRICS 11.3, 11.7). With the performance score extension also the models an
    /// agent is live with and the models with statistics rows, each entry with its <c>perfScore</c> and <c>perfStats</c>; with
    /// the retired task score only the thinking speed of each entry, as <c>taskScore</c> with empty <c>taskStats</c> (11.10).
    /// </summary>
    private static List<ReportJson> ModelEntries(ReportWindowContent content, ReportSample sample, int maxModels, bool withCost, ReportExtensions extensions,
        ReportScoreExtension scores)
    {
        var perfScore = scores == ReportScoreExtension.Perf;
        var byId = new Dictionary<string, ModelEntry>(StringComparer.Ordinal);
        ModelEntry Entry(string id) => byId.TryGetValue(id, out var entry) ? entry : byId[id] = new ModelEntry(id);
        foreach (var (key, value) in content.Usage.ByModel)
        {
            var entry = Entry(key.ModelId);
            entry.Usage += value;
            entry.Sources.Add(key.Source);
            entry.HarnessRequests[key.Source] = entry.HarnessRequests.GetValueOrDefault(key.Source) + value.Requests;
        }

        foreach (var (key, value) in content.Usage.ByMode) Entry(key.ModelId).AddMode(key, value);

        foreach (var (key, count) in sample.Facts.GeneratingModels)
        {
            if (count > 0)
            {
                var entry = Entry(key.ModelId);
                entry.Generating += count;
                entry.Sources.Add(key.Source);
            }
        }

        var perf = sample.Facts.Perf;
        if (perfScore)
        {
            foreach (var model in byId.Values)
            {
                model.Usual = true;
            }

            foreach (var agent in perf.Agents)
            {
                if (agent.Form == PerfForm.Live)
                {
                    Entry(agent.ModelId).Sources.Add(agent.Source);
                }
            }

            foreach (var (key, row) in content.Perf)
            {
                var entry = Entry(key.ModelId);
                entry.Sources.Add(key.Source);
                entry.AddPerfRow(key.Source, row);
            }

            foreach (var agent in perf.Agents)
            {
                if (byId.TryGetValue(agent.ModelId, out var entry))
                {
                    entry.PerfAgents.Add(agent);
                }
            }
        }

        if (scores != ReportScoreExtension.None)
        {
            foreach (var entry in byId.Values)
            {
                entry.Thinking = perf.ModelThinking.GetValueOrDefault(entry.Id);
            }
        }

        var entries = byId.Values
            .OrderByDescending(e => e.Usage.Output)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();
        if (entries.Count > maxModels)
        {
            var other = new ModelEntry(ReportModelIds.Other);
            foreach (var entry in entries.Skip(maxModels - 1))
            {
                other.Usage += entry.Usage;
                other.Generating += entry.Generating;
                other.Sources.UnionWith(entry.Sources);
                foreach (var (source, requests) in entry.HarnessRequests)
                    other.HarnessRequests[source] = other.HarnessRequests.GetValueOrDefault(source) + requests;
                foreach (var (mode, usage) in entry.Modes) other.AddMode(mode, usage);
                other.Usual |= entry.Usual || !perfScore;
                other.PerfAgents.AddRange(entry.PerfAgents);
                other.Thinking += entry.Thinking;
                foreach (var (source, row) in entry.PerfRows) other.AddPerfRow(source, row);
            }

            entries = [.. entries.Take(maxModels - 1), other];
        }

        return entries.Select(entry =>
        {
            var members = new List<(string, ReportJson)>
            {
                ("id", ReportJson.Of(entry.Id)),
                ("sources", ReportJson.Array(SourceOrder.Where(entry.Sources.Contains).Select(s => ReportJson.Of(SourceId(s))))),
                ("requests", ReportJson.Of(entry.Usage.Requests)),
                ("output", ReportJson.Of(entry.Usage.Output)),
                ("measuredOutput", ReportJson.Of(entry.Usage.MeasuredOutput)),
                ("measuredMs", ReportJson.Of(entry.Usage.MeasuredMs)),
                ("generating", ReportJson.Of(Math.Min(entry.Generating, MaxCount))),
            };
            if (withCost)
            {
                members.Add(("deltaMicroUsd", ReportJson.Of(entry.Usage.CostMicroUsd)));
            }

            // An entry that exists only for the performance score has zero usage and no breakdowns (METRICS 11.10, Other extensions).
            var usual = !perfScore || entry.Usual;
            if (usual && extensions.ModelHarnessRequests && entry.HarnessRequests.Count <= 8
                && entry.HarnessRequests.Values.All(IsSafeCount) && entry.HarnessRequests.Values.Sum() == entry.Usage.Requests)
                members.Add(("harnessRequests", ReportJson.Array(entry.HarnessRequests.OrderBy(p => p.Key)
                    .Where(p => p.Value > 0).Select(p => ReportJson.Object(("source", ReportJson.Of(SourceId(p.Key))), ("requests", ReportJson.Of(p.Value)))))));
            if (usual && extensions.ExecutionModes && ModesJson(entry, extensions.ModesVersion) is { } modes) members.Add(("modeUsage", modes));
            if (perfScore)
            {
                members.Add(("perfScore", ReportPerfValue.Of(entry.PerfAgents, entry.Thinking).Json));
                members.Add(("perfStats", ReportJson.Array(SourceOrder.Where(entry.PerfRows.ContainsKey)
                    .Select(s => ReportPerfRow.Json(s, entry.PerfRows[s])))));
            }
            else if (scores == ReportScoreExtension.LegacyTask)
            {
                members.Add(("taskScore", ReportPerfValue.Legacy(entry.Thinking).Json));
                members.Add(("taskStats", ReportJson.Array([])));
            }

            return ReportJson.Object(members);
        }).ToList();
    }

    private static ReportJson Delta(ReportUsage usage) => ReportJson.Object(
        ("requests", ReportJson.Of(usage.Requests)), ("output", ReportJson.Of(usage.Output)), ("input", ReportJson.Of(usage.Input)),
        ("cachedInput", ReportJson.Of(usage.CachedInput)), ("cacheWriteInput", ReportJson.Of(usage.CacheWriteInput)),
        ("reasoning", ReportJson.Of(usage.Reasoning)), ("measuredOutput", ReportJson.Of(usage.MeasuredOutput)),
        ("measuredMs", ReportJson.Of(usage.MeasuredMs)));

    private static ReportJson Counts(ReportAgentCounts agents) => ReportJson.Object(
        ("generating", ReportJson.Of(Math.Min(agents.Generating, MaxCount))), ("tools", ReportJson.Of(Math.Min(agents.Tools, MaxCount))),
        ("active", ReportJson.Of(Math.Min(agents.Active, MaxCount))));

    private static ReportJson TokS(double value) => ReportJson.Decimal(Math.Clamp(double.IsFinite(value) ? value : 0, 0, MaxTokS), 1);

    private static ReportJson Share(double value) => ReportJson.Decimal(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1), 3);

    private static ReportJson PerSecond(double value) =>
        ReportJson.Of((long)ReportJson.Round(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 9e15), 0));

    private static long BytesPerSecond(double value) => (long)ReportJson.Round(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1e12), 0);

    private sealed class ModelEntry(string id)
    {
        public string Id { get; } = id;

        public HashSet<SourceKind> Sources { get; } = [];

        public ReportUsage Usage { get; set; }

        public int Generating { get; set; }
        public Dictionary<SourceKind, long> HarnessRequests { get; } = [];
        public Dictionary<ReportModeKey, ReportUsage> Modes { get; } = [];

        /// <summary>The entry is one of METRICS 11.3 (usage or a generating agent), not one only the performance score adds.</summary>
        public bool Usual { get; set; }

        public List<ReportPerfAgent> PerfAgents { get; } = [];

        /// <summary>Unrounded <c>liveThinking</c> of the model sums of the entry's raw models.</summary>
        public double Thinking { get; set; }

        /// <summary>The statistics rows per source, added up unrounded.</summary>
        public Dictionary<SourceKind, PerfSums> PerfRows { get; } = [];

        public void AddMode(ReportModeKey key, ReportUsage usage)
        {
            key = key with { ModelId = Id };
            Modes[key] = Modes.GetValueOrDefault(key) + usage;
        }

        public void AddPerfRow(SourceKind source, PerfSums row)
        {
            if (!PerfRows.TryGetValue(source, out var held))
            {
                PerfRows[source] = held = new PerfSums();
            }

            held.Add(row);
        }
    }

    private static bool IsSafeCount(long value) => value is >= 0 and <= 9_007_199_254_740_991;

    /// <summary>
    /// The entry's mode rows under the negotiated <paramref name="version"/>: each source's totals are its service-tier
    /// attributions summed (the counters hold every kind for every response), the known attributions are the groups.
    /// </summary>
    private static ReportJson? ModesJson(ModelEntry entry, int version)
    {
        var sources = new Dictionary<SourceKind, ReportUsage>();
        var groups = new Dictionary<ReportModeRows.Group, ReportUsage>();
        foreach (var (key, usage) in entry.Modes)
        {
            if (key.Kind == ExecutionModeKind.ServiceTier)
            {
                sources[key.Source] = sources.GetValueOrDefault(key.Source) + usage;
            }

            if (key.Mode != "unknown")
            {
                var group = new ReportModeRows.Group(key.Source, key.Kind, key.Mode, key.Evidence, key.Provider);
                groups[group] = groups.GetValueOrDefault(group) + usage;
            }
        }

        var total = sources.Values.Aggregate(ReportUsage.Zero, (sum, usage) => sum + usage);
        if (sources.Keys.Any(source => !entry.Sources.Contains(source))
            || (total.Requests, total.Output, total.MeasuredOutput, total.MeasuredMs)
            != (entry.Usage.Requests, entry.Usage.Output, entry.Usage.MeasuredOutput, entry.Usage.MeasuredMs))
        {
            return null;
        }

        return ReportModeRows.Build(sources, groups, version) is { } rows ? ReportModeRows.Json(rows) : null;
    }
}
