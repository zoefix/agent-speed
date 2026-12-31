using AgentSpeed.Core.Quota.Network;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentSpeed.Core;
using AgentSpeed.Core.Locations;
using AgentSpeed.Presentation.Settings.Locations;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings.Boards;
using AgentSpeed.Presentation.Settings.Orbs;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Presentation.Titles;

namespace AgentSpeed.Presentation.Settings;

/// <summary>
/// Tolerant JSON (de)serialization: unknown properties are ignored and an invalid property falls back to its
/// default instead of discarding the whole file. A file without a usable <c>orbs</c> value migrates the single-orb
/// keys (<c>orb.*</c>), which are always written back as loaded so an older version still finds them.
/// </summary>
public static class SettingsSerializer
{
    /// <summary>Version 2 moved the redline defaults to the slider maximum (DESIGN 1).</summary>
    public const int CurrentVersion = 2;
    public const int MaxFileBytes = 1024 * 1024;

    public static string Serialize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = settings.Validated();
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", CurrentVersion);
            w.WriteString("appearance", s.Appearance.ToString());
            w.WriteString("language", s.Language.ToString());
            w.WriteString("metric", s.Metric.ToString());
            w.WriteNumber("redlineOutput", s.RedlineOutput);
            w.WriteNumber("redlineTotal", s.RedlineTotal);

            w.WriteStartObject("taskbar");
            w.WriteBoolean("show", s.ShowOnTaskbar);
            w.WriteString("mode", s.BarMode.ToString());
            w.WriteBoolean("coloredGlyph", s.BarColoredGlyph);
            w.WriteBoolean("showUnit", s.BarShowUnit);
            w.WriteBoolean("systemUsage", s.BarSystemUsage);
            w.WriteBoolean("skydive", s.BarSkydive);
            w.WriteBoolean("secondary", s.BarSecondary);
            w.WriteBoolean("intelligence", s.BarIntelligence);
            w.WriteString("quota", BarQuotaSettings.Key(s.BarQuota));
            w.WriteString("quotaPercent", BarQuotaSettings.PercentKey(s.BarQuotaPercent));
            w.WriteNumber("offset", s.TaskbarOffset);
            w.WriteString("size", TaskbarSizes.Key(s.TaskbarSize));
            w.WriteEndObject();

            w.WriteStartObject("orb");
            w.WriteBoolean("show", s.ShowOrb);
            w.WriteNumber("size", s.OrbSize);
            w.WriteNumber("opacity", Math.Round(s.OrbOpacity, 3));
            w.WriteBoolean("alwaysOnTop", s.OrbAlwaysOnTop);
            w.WriteBoolean("clickThrough", s.OrbClickThrough);
            w.WriteBoolean("fadeWhenIdle", s.OrbFadeWhenIdle);
            if (s.OrbMonitor is not null)
            {
                w.WriteString("monitor", s.OrbMonitor);
            }

            w.WriteStartObject("anchors");
            foreach (var (key, anchor) in s.OrbAnchors.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                w.WriteStartObject(key);
                w.WriteNumber("x", Math.Round(anchor.X, 5));
                w.WriteNumber("y", Math.Round(anchor.Y, 5));
                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteBoolean("showOrbs", s.ShowOrbs);
            w.WriteString("orbNames", OrbNamesModes.Key(s.OrbNames));
            w.WritePropertyName("orbs");
            OrbsJson.Write(w, s.Orbs);
            w.WritePropertyName("boards");
            BoardsJson.Write(w, s.Boards);
            w.WritePropertyName("remoteHosts");
            Core.Remote.RemoteHostsJson.Write(w, s.RemoteHosts);
            // LAN 2.1: written once it has an instance (the feed was set up); an untouched install has no `lan` value.
            if (s.Lan.Instance is not null)
            {
                w.WritePropertyName("lan");
                Core.Lan.LanSettingsJson.Write(w, s.Lan);
            }

            w.WritePropertyName("titleThemes");
            TitleThemesJson.Write(w, s.TitleThemes);

            w.WriteStartObject("effects");
            w.WriteString("intensity", s.Effects.ToString());
            w.WriteBoolean("celebratePeaks", s.CelebratePeaks);
            w.WriteBoolean("responsePulses", s.ResponsePulses);
            w.WriteEndObject();

            w.WriteStartObject("sources");
            w.WriteBoolean("codex", s.CodexEnabled);
            w.WriteBoolean("skydive", s.SkydiveEnabled);
            w.WriteBoolean("skydiveFastest", s.SkydiveFastest);
            w.WriteNumber("skydiveUsdPerThousand", s.SkydiveUsdPerThousand);
            w.WriteBoolean("claudeCode", s.ClaudeCodeEnabled);
            w.WriteBoolean("claudeDesktop", s.ClaudeDesktopEnabled);
            w.WriteBoolean("deepseek", s.DeepSeekEnabled);
            w.WriteBoolean("opencode", s.OpenCodeEnabled);
            w.WriteBoolean("gemini", s.GeminiEnabled);
            w.WriteBoolean("omp", s.OmpEnabled);
            w.WriteBoolean("antigravity", s.AntigravityEnabled);
            w.WriteBoolean("workbuddy", s.WorkBuddyEnabled);
            w.WriteBoolean("workbuddyAi", s.WorkBuddyAiEnabled);
            w.WriteBoolean("zcode", s.ZCodeEnabled);
            w.WriteBoolean("kimi", s.KimiEnabled);
            w.WriteBoolean("grokBuild", s.GrokBuildEnabled);
            w.WriteBoolean("pi", s.PiEnabled);
            w.WriteBoolean("openclaw", s.OpenClawEnabled);
            w.WriteBoolean("hermes", s.HermesEnabled);
            w.WriteBoolean("droid", s.DroidEnabled);
            w.WriteBoolean("devin", s.DevinEnabled);
            w.WriteBoolean("qoder", s.QoderEnabled);
            w.WriteBoolean("qoderCli", s.QoderCliEnabled);
            w.WriteBoolean("codebuddyCode", s.CodeBuddyCodeEnabled);
            w.WriteBoolean("openbitfun", s.OpenBitFunEnabled);
            w.WriteBoolean("commandCode", s.CommandCodeEnabled);
            w.WriteBoolean("qianwenGo", s.QianwenGoEnabled);
            w.WriteBoolean("minimaxCode", s.MinimaxCodeEnabled);
            w.WriteBoolean("alma", s.AlmaEnabled);
            // The single folders of an earlier version go back exactly as loaded, so a downgrade still finds them (METRICS 2.1).
            foreach (var (folder, path) in s.LegacyRoots)
            {
                w.WriteString(folder.LegacyKey(), path);
            }

            w.WriteEndObject();

            if (s.StoredLocations is { } locations)
            {
                w.WritePropertyName("sourceLocations");
                locations.Write(w);
            }

            w.WriteStartObject("dashboard");
            w.WriteNumber("chartSeconds", s.ChartSeconds);
            w.WriteBoolean("agentsExpanded", s.AgentsExpanded);
            WriteNullableString(w, "heroLastTitle", s.HeroLastTitle);
            w.WriteEndObject();

            w.WriteStartObject("history");
            WriteWindowFrame(w, "window", s.HistoryWindow);
            w.WriteString("modeKind", s.HistoryModeKind == ExecutionModeKind.Speed ? "speed" : "effort");
            w.WriteStartObject("perfSort");
            w.WriteString("column", PerfSortName(s.HistoryPerfSort.Column));
            w.WriteBoolean("descending", s.HistoryPerfSort.Descending);
            w.WriteEndObject();

            w.WriteEndObject();

            w.WriteString("shareKind", ShareKinds.Key(s.ShareKind));
            w.WriteBoolean("shareShowsCost", s.ShareShowsCost);
            if (s.ShareRecentTitles.Count > 0)
            {
                w.WriteStartObject("shareRecentTitles");
                foreach (var (language, recent) in s.ShareRecentTitles)
                {
                    w.WriteStartArray(language);
                    foreach (var index in recent)
                    {
                        w.WriteNumberValue(index);
                    }

                    w.WriteEndArray();
                }

                w.WriteEndObject();
            }

            WriteWindowFrame(w, "shareWindow", s.ShareWindow);

            w.WriteStartObject("cost");
            w.WriteString("currency", s.Cost.Currency);
            w.WriteString("liveUnit", s.Cost.LiveUnit == LiveUnit.Cost ? "cost" : "tokens");
            w.WriteStartArray("subscriptions");
            foreach (var key in s.Cost.SubscriptionKeys)
            {
                w.WriteStringValue(key);
            }

            w.WriteEndArray();
            w.WriteBoolean("includeSubscriptions", s.Cost.IncludeSubscriptions);
            w.WriteBoolean("syncPrices", s.Cost.SyncPrices);
            if (s.Cost.HistoryIncludeSubscriptions is { } historyInclude)
            {
                w.WriteBoolean("historyIncludeSubscriptions", historyInclude);
            }
            else
            {
                w.WriteNull("historyIncludeSubscriptions");
            }

            w.WriteEndObject();

            w.WriteStartObject("traffic");
            w.WriteBoolean("enabled", s.Traffic.Enabled);
            w.WriteBoolean("includeTools", s.Traffic.IncludeTools);
            w.WriteString("unit", s.Traffic.Bits ? "bits" : "bytes");
            w.WriteString("bar", TrafficSettings.Key(s.Traffic.Bar));
            w.WriteEndObject();

            w.WriteStartObject("network");
            w.WriteBoolean("enabled", s.NetworkEnabled);
            w.WriteEndObject();

            if (!s.CharactersSetAside.IsEmpty)
            {
                s.CharactersSetAside.Write(w, "charactersSetAside");
            }

            w.WriteBoolean("quotaCodex", s.Quota.Codex);
            w.WriteBoolean("quotaClaudeDesktop", s.Quota.ClaudeDesktop);
            w.WriteBoolean("quotaQianwenGo", s.Quota.QianwenGo);
            w.WriteBoolean("quotaClaudeCli", s.Quota.ClaudeCli);
            if (s.Quota.CliInviteDismissed)
            {
                w.WriteString("quotaCliInvite", "dismissed");
            }

            w.WriteBoolean("quotaGrokBuild", s.Quota.GrokBuild);
            w.WriteBoolean("quotaGrokBuildLive", s.Quota.GrokBuildLive);
            w.WriteBoolean("quotaDevin", s.Quota.Devin);
            w.WriteBoolean("quotaAntigravity", s.Quota.Antigravity);
            w.WriteBoolean("quotaKimi", s.Quota.Kimi);
            w.WriteBoolean("quotaGemini", s.Quota.Gemini);
            w.WriteBoolean("quotaDroid", s.Quota.Droid);
            w.WriteBoolean("quotaZcode", s.Quota.Zcode);
            w.WriteString("quotaZcodeRegion", s.Quota.ZcodeRegion.Key());
            w.WriteBoolean("quotaQoder", s.Quota.Qoder);
            w.WriteBoolean("quotaWorkBuddy", s.Quota.WorkBuddy);

            ReportSettingsJson.Write(w, s.Report);

            w.WriteStartObject("updates");
            w.WriteBoolean("autoCheck", s.AutoCheckUpdates);
            WriteNullableString(w, "lastCheck", s.LastUpdateCheck?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            WriteNullableString(w, "skippedVersion", s.SkippedVersion);
            WriteNullableString(w, "notifiedVersion", s.NotifiedVersion);
            w.WriteEndObject();

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <exception cref="JsonException">The text is not a JSON object.</exception>
    public static AppSettings Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = 16,
        });

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings root must be an object.");
        }

        var d = AppSettings.Default;
        var taskbar = Child(root, "taskbar");
        var orb = Child(root, "orb");
        var effects = Child(root, "effects");
        var sources = Child(root, "sources");
        var dashboard = Child(root, "dashboard");
        var updates = Child(root, "updates");
        var history = Child(root, "history");
        var cost = Child(root, "cost");
        var network = Child(root, "network");
        var traffic = Child(root, "traffic");
        var report = Child(root, "report");

        // DESIGN 10: an earlier build's `traffic.bar = intelligence` becomes the network block off and the 性能 switch on.
        var storedBar = ReadString(traffic, "bar");
        var legacyIntelligence = storedBar == TrafficSettings.LegacyIntelligenceKey;

        var settings = new AppSettings
        {
            Appearance = ReadEnum(root, "appearance", d.Appearance),
            Language = ReadEnum(root, "language", d.Language),
            Metric = ReadEnum<SpeedMetric>(root, "metric", d.Metric),
            RedlineOutput = ReadDouble(root, "redlineOutput", ReadDouble(root, "redline", d.RedlineOutput)),
            RedlineTotal = ReadDouble(root, "redlineTotal", d.RedlineTotal),
            ShowOnTaskbar = ReadBool(taskbar, "show", d.ShowOnTaskbar),
            BarMode = ReadEnum(taskbar, "mode", d.BarMode),
            BarColoredGlyph = ReadBool(taskbar, "coloredGlyph", d.BarColoredGlyph),
            BarShowUnit = ReadBool(taskbar, "showUnit", d.BarShowUnit),
            BarSystemUsage = ReadBool(taskbar, "systemUsage", d.BarSystemUsage),
            BarSkydive = ReadBool(taskbar, "skydive", d.BarSkydive),
            BarSecondary = ReadBool(taskbar, "secondary", d.BarSecondary),
            BarIntelligence = legacyIntelligence || ReadBool(taskbar, "intelligence", d.BarIntelligence),
            BarQuota = BarQuotaSettings.Parse(ReadString(taskbar, "quota")),
            BarQuotaPercent = BarQuotaSettings.ParsePercent(ReadString(taskbar, "quotaPercent")),
            TaskbarOffset = ReadDouble(taskbar, "offset", d.TaskbarOffset),
            TaskbarSize = TaskbarSizes.Parse(ReadString(taskbar, "size")),
            ShowOrb = ReadBool(orb, "show", d.ShowOrb),
            ShowOrbs = ReadBool(root, "showOrbs", ReadBool(orb, "show", d.ShowOrb)),
            OrbNames = OrbNamesModes.Parse(ReadString(root, "orbNames")),
            OrbSize = ReadDouble(orb, "size", d.OrbSize),
            OrbOpacity = ReadDouble(orb, "opacity", d.OrbOpacity),
            OrbAlwaysOnTop = ReadBool(orb, "alwaysOnTop", d.OrbAlwaysOnTop),
            OrbClickThrough = ReadBool(orb, "clickThrough", d.OrbClickThrough),
            OrbFadeWhenIdle = ReadBool(orb, "fadeWhenIdle", d.OrbFadeWhenIdle),
            OrbMonitor = ReadString(orb, "monitor"),
            OrbAnchors = ReadAnchors(orb),
            Effects = ReadEnum(effects, "intensity", d.Effects),
            CelebratePeaks = ReadBool(effects, "celebratePeaks", d.CelebratePeaks),
            ResponsePulses = ReadBool(effects, "responsePulses", d.ResponsePulses),
            CodexEnabled = ReadBool(sources, "codex", d.CodexEnabled),
            SkydiveEnabled = ReadBool(sources, "skydive", ReadBool(sources, "codex", d.SkydiveEnabled)),
            SkydiveFastest = ReadBool(sources, "skydiveFastest", false),
            SkydiveUsdPerThousand = Math.Clamp(ReadDouble(sources, "skydiveUsdPerThousand", d.SkydiveUsdPerThousand), 0, 100000),
            ClaudeCodeEnabled = ReadBool(sources, "claudeCode", d.ClaudeCodeEnabled),
            ClaudeDesktopEnabled = ReadBool(sources, "claudeDesktop", d.ClaudeDesktopEnabled),
            DeepSeekEnabled = ReadBool(sources, "deepseek", d.DeepSeekEnabled),
            OpenCodeEnabled = ReadBool(sources, "opencode", d.OpenCodeEnabled),
            GeminiEnabled = ReadBool(sources, "gemini", d.GeminiEnabled),
            OmpEnabled = ReadBool(sources, "omp", d.OmpEnabled),
            AntigravityEnabled = ReadBool(sources, "antigravity", d.AntigravityEnabled),
            WorkBuddyEnabled = ReadBool(sources, "workbuddy", d.WorkBuddyEnabled),
            WorkBuddyAiEnabled = ReadBool(sources, "workbuddyAi", d.WorkBuddyAiEnabled),
            ZCodeEnabled = ReadBool(sources, "zcode", d.ZCodeEnabled),
            KimiEnabled = ReadBool(sources, "kimi", d.KimiEnabled),
            GrokBuildEnabled = ReadBool(sources, "grokBuild", d.GrokBuildEnabled),
            PiEnabled = ReadBool(sources, "pi", d.PiEnabled),
            OpenClawEnabled = ReadBool(sources, "openclaw", d.OpenClawEnabled),
            HermesEnabled = ReadBool(sources, "hermes", d.HermesEnabled),
            DroidEnabled = ReadBool(sources, "droid", d.DroidEnabled),
            DevinEnabled = ReadBool(sources, "devin", d.DevinEnabled),
            QoderEnabled = ReadBool(sources, "qoder", d.QoderEnabled),
            QoderCliEnabled = ReadBool(sources, "qoderCli", d.QoderCliEnabled),
            CodeBuddyCodeEnabled = ReadBool(sources, "codebuddyCode", d.CodeBuddyCodeEnabled),
            OpenBitFunEnabled = ReadBool(sources, "openbitfun", d.OpenBitFunEnabled),
            CommandCodeEnabled = ReadBool(sources, "commandCode", d.CommandCodeEnabled),
            QianwenGoEnabled = ReadBool(sources, "qianwenGo", d.QianwenGoEnabled),
            MinimaxCodeEnabled = ReadBool(sources, "minimaxCode", d.MinimaxCodeEnabled),
            AlmaEnabled = ReadBool(sources, "alma", d.AlmaEnabled),
            LegacyRoots = ReadLegacyRoots(sources),
            StoredLocations = root.TryGetProperty("sourceLocations", out var locations) ? LocationLists.Read(locations) : null,
            HistoryWindow = ReadWindowFrame(history is { } h ? Child(h, "window") : null, WindowFrame.ValidHistory),
            HistoryModeKind = ReadString(history, "modeKind") == "speed" ? ExecutionModeKind.Speed : ExecutionModeKind.Effort,
            HistoryPerfSort = ReadPerfSort(history is { } ph ? Child(ph, "perfSort") : null),
            ShareKind = ShareKinds.Parse(ReadString(root, "shareKind")) ?? d.ShareKind,
            ShareShowsCost = ReadBool(root, "shareShowsCost", d.ShareShowsCost),
            ShareRecentTitles = ReadRecentTitles(root),
            ShareWindow = ReadWindowFrame(Child(root, "shareWindow"), WindowFrame.ValidShare),
            ChartSeconds = (int)Math.Round(ReadDouble(dashboard, "chartSeconds", d.ChartSeconds)),
            AgentsExpanded = ReadBool(dashboard, "agentsExpanded", d.AgentsExpanded),
            HeroLastTitle = ReadString(dashboard, "heroLastTitle"),
            AutoCheckUpdates = ReadBool(updates, "autoCheck", d.AutoCheckUpdates),
            LastUpdateCheck = ReadTimestamp(updates, "lastCheck"),
            SkippedVersion = ReadString(updates, "skippedVersion"),
            NotifiedVersion = ReadString(updates, "notifiedVersion"),
            NetworkEnabled = ReadBool(network, "enabled", d.NetworkEnabled),
            Cost = ReadCost(cost),
            Traffic = new TrafficSettings
            {
                Enabled = ReadBool(traffic, "enabled", TrafficSettings.Default.Enabled),
                IncludeTools = ReadBool(traffic, "includeTools", TrafficSettings.Default.IncludeTools),
                Unit = ReadString(traffic, "unit") == "bits" ? TrafficUnit.Bits : TrafficUnit.Bytes,
                Bar = TrafficSettings.ParseBar(storedBar),
            },
            Report = ReportSettingsJson.Read(report),
        };

        var fileVersion = ReadDouble(root, "version", 1);
        if (fileVersion < 2)
        {
            settings = MigrateRedlineDefaults(settings);
        }

        var validated = settings.Validated();
        var orbs = root.TryGetProperty("orbs", out var orbsValue) ? OrbsJson.Read(orbsValue) : null;
        // An absent value is a fresh install or an older version: Vehicles, no custom sets (DESIGN 1, Persistence).
        var titles = root.TryGetProperty("titleThemes", out var titlesValue) ? TitleThemesJson.Read(titlesValue) : null;
        var boards = root.TryGetProperty("boards", out var boardsValue) ? BoardsJson.Read(boardsValue) : BoardsDocument.Empty;
        var remoteHosts = root.TryGetProperty("remoteHosts", out var hostsValue)
            ? Core.Remote.RemoteHostsJson.Read(hostsValue)
            : Core.Remote.RemoteHostsDocument.Empty;
        var lan = root.TryGetProperty("lan", out var lanValue) ? Core.Lan.LanSettingsJson.Read(lanValue) : Core.Lan.LanSettings.Default;
        return validated with
        {
            Orbs = orbs ?? OrbsMigration.FromLegacy(validated), Boards = boards, TitleThemes = titles ?? TitleThemesDocument.Default,
            RemoteHosts = remoteHosts, Lan = lan,
            CharactersSetAside = root.TryGetProperty("charactersSetAside", out var aside) ? CharacterSetAside.Read(aside) : CharacterSetAside.Empty,
            Quota = new QuotaSettings
            {
                Codex = ReadBool(root, "quotaCodex", QuotaSettings.Default.Codex),
                ClaudeDesktop = ReadBool(root, "quotaClaudeDesktop", QuotaSettings.Default.ClaudeDesktop),
                QianwenGo = ReadBool(root, "quotaQianwenGo", QuotaSettings.Default.QianwenGo),
                ClaudeCli = ReadBool(root, "quotaClaudeCli", QuotaSettings.Default.ClaudeCli),
                CliInviteDismissed = ReadString(root, "quotaCliInvite") == "dismissed",
                GrokBuild = ReadBool(root, "quotaGrokBuild", QuotaSettings.Default.GrokBuild),
                GrokBuildLive = ReadBool(root, "quotaGrokBuildLive", QuotaSettings.Default.GrokBuildLive),
                Devin = ReadBool(root, "quotaDevin", QuotaSettings.Default.Devin),
                Antigravity = ReadBool(root, "quotaAntigravity", QuotaSettings.Default.Antigravity),
                Kimi = ReadBool(root, "quotaKimi", QuotaSettings.Default.Kimi),
                Gemini = ReadBool(root, "quotaGemini", QuotaSettings.Default.Gemini),
                Droid = ReadBool(root, "quotaDroid", QuotaSettings.Default.Droid),
                Zcode = ReadBool(root, "quotaZcode", QuotaSettings.Default.Zcode),
                ZcodeRegion = QuotaRequests.RegionOf(ReadString(root, "quotaZcodeRegion")),
                Qoder = ReadBool(root, "quotaQoder", QuotaSettings.Default.Qoder),
                WorkBuddy = ReadBool(root, "quotaWorkBuddy", QuotaSettings.Default.WorkBuddy),
            },
        };
    }

    /// <summary>
    /// A redline stored as the old default (400 / 200 000 tok/s) counts as never set and moves to the new default; any
    /// other value is kept. Runs once: files are written as version 2 afterwards.
    /// </summary>
    internal static AppSettings MigrateRedlineDefaults(AppSettings settings) => settings with
    {
        RedlineOutput = settings.RedlineOutput == HeatMath.ReferenceRedline ? HeatMath.DefaultRedline : settings.RedlineOutput,
        RedlineTotal = settings.RedlineTotal == HeatMath.ReferenceRedlineTotal ? HeatMath.DefaultRedlineTotal : settings.RedlineTotal,
    };

    private static CostSettings ReadCost(JsonElement? cost)
    {
        var d = CostSettings.Default;
        if (cost is not { } c)
        {
            return d;
        }

        var subscriptions = c.TryGetProperty("subscriptions", out var list) && list.ValueKind == JsonValueKind.Array
            ? CostSettings.ParseSubscriptions(list.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Take(64)
                .Select(e => e.GetString()))
            : SourceSet.Empty;
        bool? historyInclude = c.TryGetProperty("historyIncludeSubscriptions", out var h) && h.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? h.ValueKind == JsonValueKind.True
            : null;
        return new CostSettings
        {
            Currency = ReadString(c, "currency") is { Length: > 0 and <= 8 } code ? code : d.Currency,
            LiveUnit = ReadString(c, "liveUnit") == "cost" ? LiveUnit.Cost : LiveUnit.Tokens,
            Subscriptions = subscriptions,
            IncludeSubscriptions = ReadBool(c, "includeSubscriptions", d.IncludeSubscriptions),
            SyncPrices = ReadBool(c, "syncPrices", d.SyncPrices),
            HistoryIncludeSubscriptions = historyInclude,
        }.Validated();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static bool ReadBool(JsonElement? parent, string name, bool fallback)
    {
        if (parent is not { } p || !p.TryGetProperty(name, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    private static double ReadDouble(JsonElement? parent, string name, double fallback)
    {
        if (parent is not { } p || !p.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }

        return value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;
    }

    /// <summary>The single-folder values of earlier versions that are strings (<c>sources.codexRoot</c>, …).</summary>
    private static LegacyLocations ReadLegacyRoots(JsonElement? sources)
    {
        var roots = LegacyLocations.Empty;
        foreach (var folder in LocationFolders.All)
        {
            if (ReadString(sources, folder.LegacyKey()) is { } path)
            {
                roots = roots.With(folder, path);
            }
        }

        return roots;
    }

    private static string? ReadString(JsonElement? parent, string name)
    {
        if (parent is not { } p || !p.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement? parent, string name)
    {
        var text = ReadString(parent, name);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64)
        {
            return null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value.ToUniversalTime()
            : null;
    }

    /// <summary>The 性能表現 table's remembered sort; anything unknown is the default (score, descending).</summary>
    private static History.Perf.PerfSort ReadPerfSort(JsonElement? sort)
    {
        if (sort is not { ValueKind: JsonValueKind.Object } value)
        {
            return History.Perf.PerfSort.Default;
        }

        var column = Enum.GetValues<History.Perf.PerfSortColumn>()
            .Cast<History.Perf.PerfSortColumn?>()
            .FirstOrDefault(c => PerfSortName(c!.Value) == ReadString(value, "column"));
        return column is { } known
            ? new History.Perf.PerfSort(known, ReadBool(value, "descending", true))
            : History.Perf.PerfSort.Default;
    }

    private static string PerfSortName(History.Perf.PerfSortColumn column) => column switch
    {
        History.Perf.PerfSortColumn.Model => "model",
        History.Perf.PerfSortColumn.Score => "score",
        History.Perf.PerfSortColumn.Usual => "usual",
        History.Perf.PerfSortColumn.Timed => "timed",
        History.Perf.PerfSortColumn.Throughput => "throughput",
        History.Perf.PerfSortColumn.Latency => "latency",
        History.Perf.PerfSortColumn.Reasoning => "reasoning",
        History.Perf.PerfSortColumn.Pace => "pace",
        History.Perf.PerfSortColumn.ToolTime => "toolTime",
        History.Perf.PerfSortColumn.ToolSuccess => "toolSuccess",
        _ => "cache",
    };

    private static WindowFrame? ReadWindowFrame(JsonElement? window, Func<WindowFrame?, WindowFrame?> valid)
    {
        if (window is null)
        {
            return null;
        }

        var frame = new WindowFrame(
            ReadDouble(window, "left", double.NaN),
            ReadDouble(window, "top", double.NaN),
            ReadDouble(window, "width", double.NaN),
            ReadDouble(window, "height", double.NaN),
            ReadBool(window, "maximized", false));
        return valid(frame);
    }

    private static void WriteWindowFrame(Utf8JsonWriter writer, string name, WindowFrame? window)
    {
        if (window is not { } frame)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteNumber("left", Math.Round(frame.Left, 2));
        writer.WriteNumber("top", Math.Round(frame.Top, 2));
        writer.WriteNumber("width", Math.Round(frame.Width, 2));
        writer.WriteNumber("height", Math.Round(frame.Height, 2));
        writer.WriteBoolean("maximized", frame.Maximized);
        writer.WriteEndObject();
    }

    /// <summary><c>shareRecentTitles</c>: per app language, the non-negative indices, at most the last 2048.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<int>> ReadRecentTitles(JsonElement root)
    {
        if (!root.TryGetProperty("shareRecentTitles", out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return ShareRecentTitleMap.Empty;
        }

        var lists = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!LanguageCodes.All.Contains(property.Name) || property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            lists[property.Name] = property.Value.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var index) && index >= 0)
                .Select(e => e.GetInt32())
                .ToArray();
        }

        return ShareRecentTitleMap.Clean(lists);
    }

    private static T ReadEnum<T>(JsonElement? parent, string name, T fallback)
        where T : struct, Enum
    {
        var text = ReadString(parent, name);
        if (text is null || text.Length is 0 or > 64 || char.IsDigit(text[0]) || text[0] == '-')
        {
            return fallback;
        }

        return Enum.TryParse<T>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : fallback;
    }

    private static ImmutableDictionary<string, OrbAnchor> ReadAnchors(JsonElement? orb)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, OrbAnchor>(StringComparer.OrdinalIgnoreCase);
        if (orb is not { } o || !o.TryGetProperty("anchors", out var anchors) || anchors.ValueKind != JsonValueKind.Object)
        {
            return builder.ToImmutable();
        }

        foreach (var property in anchors.EnumerateObject())
        {
            if (builder.Count >= AppSettings.MaxStoredMonitors || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var x = ReadDouble(property.Value, "x", double.NaN);
            var y = ReadDouble(property.Value, "y", double.NaN);
            if (double.IsFinite(x) && double.IsFinite(y))
            {
                builder[property.Name] = new OrbAnchor(x, y);
            }
        }

        return builder.ToImmutable();
    }
}
