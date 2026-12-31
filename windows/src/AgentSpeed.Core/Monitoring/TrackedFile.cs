using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.Gemini;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Omp;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.WorkBuddy;

namespace AgentSpeed.Core.Monitoring;

internal enum RootFamily
{
    Codex,
    Claude,
    DeepSeek,
    Gemini,
    Omp,

    /// <summary>One SQLite database per conversation, ordered and tracked like a file (METRICS 5.4).</summary>
    Antigravity,

    /// <summary>The China edition's <c>projects</c> folder (METRICS 4.9).</summary>
    WorkBuddy,

    /// <summary>The international edition's <c>projects</c> folder; same layout and parser as <see cref="WorkBuddy"/>.</summary>
    WorkBuddyAi,

    /// <summary>One SQLite database instead of transcript files (METRICS 5.2).</summary>
    OpenCode,
    ZCode,
    Kimi,
    GrokBuild,

    /// <summary>Pi's sessions folder, the custom session folder of its settings and PI-Desktop's sessions folder (METRICS 4.13).</summary>
    Pi,

    /// <summary>Agent databases read by <see cref="OpenClaw.OpenClawSource"/>; its roots are watched only (METRICS 4.14).</summary>
    OpenClaw,

    /// <summary>Log folders read by <see cref="Hermes.HermesSource"/>; watched only, never enumerated as transcripts (METRICS 4.15).</summary>
    Hermes,

    /// <summary>Factory Droid's sessions folder: transcripts read with their settings files (METRICS 4.16).</summary>
    Droid,

    /// <summary>The folder of a Devin CLI database read by <see cref="Devin.DevinSource"/>; watched only (METRICS 4.17).</summary>
    Devin,

    /// <summary>The folder of a Qoder IDE chat database read by <see cref="Qoder.QoderSource"/>; watched only (METRICS 4.18).</summary>
    Qoder,

    /// <summary>A Qoder CLI <c>projects</c> folder: Claude's transcript format, read by the Claude parser's Qoder CLI rules (METRICS 4.19).</summary>
    QoderCli,

    /// <summary>A CodeBuddy Code <c>projects</c> folder: WorkBuddy's layout and parser, detected by the folder itself (METRICS 4.20).</summary>
    CodeBuddyCode,

    /// <summary>An OpenBitFun ledger or a home's <c>projects</c> folder read by <see cref="OpenBitFun.OpenBitFunSource"/>; watched only (METRICS 4.21).</summary>
    OpenBitFun,

    /// <summary>A Command Code <c>projects</c> folder: one transcript per session, one folder below the root (METRICS 4.22).</summary>
    CommandCode,

    /// <summary>Qianwen Go desktop sessions (METRICS 4.23).</summary>
    QianwenGo,

    /// <summary>The folder of a MiniMax Code runtime database read by <see cref="MinimaxCode.MinimaxCodeSource"/>; watched only (METRICS 4.24).</summary>
    MinimaxCode,

    /// <summary>Alma's chat database read by <see cref="Alma.AlmaSource"/>; its folder is neither a root nor watched (METRICS 4.25).</summary>
    Alma,
}

/// <summary>Per-family file rules: names, parser and the sources it can produce (METRICS 2 and 4).</summary>
internal static class Families
{
    /// <summary>Families read from transcript files, in a stable order.</summary>
    public static readonly RootFamily[] FileFamilies =
        [
            RootFamily.Codex, RootFamily.Claude, RootFamily.DeepSeek, RootFamily.Gemini, RootFamily.Omp, RootFamily.Antigravity,
            RootFamily.WorkBuddy, RootFamily.WorkBuddyAi, RootFamily.Kimi, RootFamily.GrokBuild, RootFamily.Pi, RootFamily.Droid,
            RootFamily.QoderCli, RootFamily.CodeBuddyCode, RootFamily.CommandCode, RootFamily.QianwenGo,
        ];

    public static TranscriptNaming Naming(RootFamily family) => family switch
    {
        RootFamily.Codex => TranscriptNaming.CodexRollout,
        RootFamily.DeepSeek => TranscriptNaming.DshSession,
        RootFamily.Gemini => TranscriptNaming.GeminiSession,
        RootFamily.Omp => TranscriptNaming.OmpSession,
        RootFamily.Antigravity => TranscriptNaming.AntigravityDatabase,
        RootFamily.WorkBuddy or RootFamily.WorkBuddyAi or RootFamily.CodeBuddyCode => TranscriptNaming.WorkBuddySession,
        RootFamily.OpenCode => TranscriptNaming.OpenCodeDatabase,
        RootFamily.ZCode => TranscriptNaming.ZCodeDatabase,
        RootFamily.Kimi => TranscriptNaming.KimiSession,
        RootFamily.GrokBuild => TranscriptNaming.GrokBuildSession,
        RootFamily.Pi => TranscriptNaming.PiSession,
        RootFamily.OpenClaw => TranscriptNaming.OpenClawDatabase,
        RootFamily.Hermes => TranscriptNaming.HermesLog,
        RootFamily.Droid => TranscriptNaming.DroidSession,
        RootFamily.Devin => TranscriptNaming.DevinDatabase,
        RootFamily.Qoder => TranscriptNaming.QoderDatabase,
        RootFamily.OpenBitFun => TranscriptNaming.OpenBitFunFiles,
        RootFamily.CommandCode => TranscriptNaming.CommandCodeSession,
        RootFamily.QianwenGo => TranscriptNaming.QianwenGoSession,
        RootFamily.MinimaxCode => TranscriptNaming.MinimaxCodeDatabase,
        _ => TranscriptNaming.Jsonl,
    };

    /// <param name="root">The root the file was found in (omp and the WorkBuddy format decide sub-agents by the path below it).</param>
    /// <param name="quota">Receives Codex's limits (QUOTAS 3); only this computer's live files pass one.</param>
    public static TranscriptParser CreateParser(RootFamily family, string path, IDeduper deduper, string root = "",
        Quota.CodexQuotaCollector? quota = null) => family switch
    {
        RootFamily.Codex => new CodexParser(path, deduper) { Quota = quota },
        RootFamily.DeepSeek => new DshParser(path, deduper),
        RootFamily.Gemini => new GeminiParser(path, deduper),
        RootFamily.Claude => new ClaudeParser(path, deduper),
        RootFamily.Omp => new OmpParser(path, deduper, root),
        RootFamily.Antigravity => new AntigravityParser(path, deduper),
        RootFamily.WorkBuddy => new WorkBuddyParser(path, deduper, SourceKind.WorkBuddy, root),
        RootFamily.WorkBuddyAi => new WorkBuddyParser(path, deduper, SourceKind.WorkBuddyAi, root),
        RootFamily.Kimi => new Kimi.KimiParser(path, deduper),
        RootFamily.GrokBuild => new GrokBuild.GrokParser(path, deduper),
        RootFamily.Pi => Pi.PiParser.ForPath(path, deduper),
        RootFamily.Droid => new Droid.DroidParser(path, deduper),
        RootFamily.QoderCli => ClaudeParser.ForQoderCli(path, deduper),
        RootFamily.CodeBuddyCode => new WorkBuddyParser(path, deduper, SourceKind.CodeBuddyCode, root),
        RootFamily.CommandCode => new CommandCode.CommandCodeParser(path, deduper),
        RootFamily.QianwenGo => new QianwenGo.QianwenGoParser(path, deduper),
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    /// <summary>Antigravity databases are queried; every other family is a file read by its extension.</summary>
    public static TranscriptTailer CreateTailer(RootFamily family, string path) =>
        family == RootFamily.Antigravity ? new AntigravityTailer(path)
        : family == RootFamily.GrokBuild ? new GrokBuild.GrokTailer(path)
        : family == RootFamily.Droid ? new Droid.DroidTailer(path) : TranscriptTailer.For(path);

    /// <summary>True when any source of the family is enabled.</summary>
    public static bool IsEnabled(RootFamily family, IReadOnlySet<SourceKind> enabled) => family switch
    {
        RootFamily.Codex => enabled.Contains(SourceKind.Codex),
        RootFamily.Claude => enabled.Contains(SourceKind.ClaudeCode) || enabled.Contains(SourceKind.ClaudeDesktop),
        RootFamily.DeepSeek => enabled.Contains(SourceKind.DeepSeek),
        RootFamily.Gemini => enabled.Contains(SourceKind.Gemini),
        RootFamily.Omp => enabled.Contains(SourceKind.Omp),
        RootFamily.Antigravity => enabled.Contains(SourceKind.Antigravity),
        RootFamily.WorkBuddy => enabled.Contains(SourceKind.WorkBuddy),
        RootFamily.WorkBuddyAi => enabled.Contains(SourceKind.WorkBuddyAi),
        RootFamily.OpenCode => enabled.Contains(SourceKind.OpenCode),
        RootFamily.ZCode => enabled.Contains(SourceKind.ZCode),
        RootFamily.Kimi => enabled.Contains(SourceKind.Kimi),
        RootFamily.GrokBuild => enabled.Contains(SourceKind.GrokBuild),
        RootFamily.Pi => enabled.Contains(SourceKind.Pi),
        RootFamily.OpenClaw => enabled.Contains(SourceKind.OpenClaw),
        RootFamily.Hermes => enabled.Contains(SourceKind.Hermes),
        RootFamily.Droid => enabled.Contains(SourceKind.Droid),
        RootFamily.Devin => enabled.Contains(SourceKind.Devin),
        RootFamily.Qoder => enabled.Contains(SourceKind.Qoder),
        RootFamily.QoderCli => enabled.Contains(SourceKind.QoderCli),
        RootFamily.CodeBuddyCode => enabled.Contains(SourceKind.CodeBuddyCode),
        RootFamily.OpenBitFun => enabled.Contains(SourceKind.OpenBitFun),
        RootFamily.CommandCode => enabled.Contains(SourceKind.CommandCode),
        RootFamily.QianwenGo => enabled.Contains(SourceKind.QianwenGo),
        RootFamily.MinimaxCode => enabled.Contains(SourceKind.MinimaxCode),
        RootFamily.Alma => enabled.Contains(SourceKind.Alma),
        _ => false,
    };

    public static RootFamily Of(SourceKind source) => source switch
    {
        SourceKind.Codex => RootFamily.Codex,
        SourceKind.DeepSeek => RootFamily.DeepSeek,
        SourceKind.Gemini => RootFamily.Gemini,
        SourceKind.OpenCode => RootFamily.OpenCode,
        SourceKind.Omp => RootFamily.Omp,
        SourceKind.Antigravity => RootFamily.Antigravity,
        SourceKind.WorkBuddy => RootFamily.WorkBuddy,
        SourceKind.WorkBuddyAi => RootFamily.WorkBuddyAi,
        SourceKind.ZCode => RootFamily.ZCode,
        SourceKind.Kimi => RootFamily.Kimi,
        SourceKind.GrokBuild => RootFamily.GrokBuild,
        SourceKind.Pi => RootFamily.Pi,
        SourceKind.OpenClaw => RootFamily.OpenClaw,
        SourceKind.Hermes => RootFamily.Hermes,
        SourceKind.Droid => RootFamily.Droid,
        SourceKind.Devin => RootFamily.Devin,
        SourceKind.Qoder => RootFamily.Qoder,
        SourceKind.QoderCli => RootFamily.QoderCli,
        SourceKind.CodeBuddyCode => RootFamily.CodeBuddyCode,
        SourceKind.OpenBitFun => RootFamily.OpenBitFun,
        SourceKind.CommandCode => RootFamily.CommandCode,
        SourceKind.QianwenGo => RootFamily.QianwenGo,
        SourceKind.MinimaxCode => RootFamily.MinimaxCode,
        SourceKind.Alma => RootFamily.Alma,
        _ => RootFamily.Claude,
    };
}

/// <summary>One root folder of a source family (Codex sessions, Claude projects shared by Code and Desktop, …).</summary>
/// <param name="naming">The layout of its files when it is not the family's (an Orca session folder's slots); null: the family's.</param>
internal sealed class SourceRoot(RootFamily family, string path, bool enabled, TranscriptNaming? naming = null)
{
    public RootFamily Family { get; } = family;

    public TranscriptNaming Naming { get; } = naming ?? Families.Naming(family);

    public string Path { get; } = path;

    /// <summary>
    /// The folder whose existence makes the source detected (METRICS 2): the root itself, except for WorkBuddy, whose data
    /// folder counts even before its <c>projects</c> folder exists.
    /// </summary>
    public string DetectionPath { get; } =
        (family is RootFamily.WorkBuddy or RootFamily.WorkBuddyAi) && path.Length > 0 ? WorkBuddyPaths.DataFolderOf(path) : path;

    public bool Enabled { get; } = enabled;

    public bool Available { get; set; }

    public bool Seeded { get; set; }
}

/// <summary>A discovered transcript: its tailer, its parser and what was last observed on disk.</summary>
internal sealed class TrackedFile
{
    public TrackedFile(SourceRoot root, string path, IDeduper deduper, Quota.CodexQuotaCollector? quota = null)
    {
        Root = root;
        Tailer = Families.CreateTailer(root.Family, path);
        Parser = Families.CreateParser(root.Family, path, deduper, root.Path, quota);
    }

    public SourceRoot Root { get; }

    public string Path => Tailer.Path;

    public TranscriptTailer Tailer { get; }

    public TranscriptParser Parser { get; }

    public long KnownLength { get; set; } = -1;

    public DateTime KnownWriteUtc { get; set; }

    public int PushedVersion { get; set; } = -1;

    /// <summary>The configured values' version the agent was last pushed with.</summary>
    public int PushedConfiguredVersion { get; set; } = -1;

    public bool Unreadable { get; set; }

    /// <summary>Changed while a recent read was still within its rate limit (Antigravity, METRICS 5.4); read on the next poll.</summary>
    public bool Dirty { get; set; }

    /// <summary>Its position among the files seeding read (startup order); null when seeding did not read it.</summary>
    public long? SeedOrder { get; set; }
}
