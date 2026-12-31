namespace AgentSpeed.Core.Locations;

/// <summary>
/// The folders an automatic entry stands for in Settings (DESIGN 5): the default locations of METRICS 2 as a user would pick
/// them (data folders, not their <c>projects</c> or <c>conversations</c> folders), from this process's environment.
/// </summary>
public static class AutomaticLocations
{
    /// <summary>Every default location of the folder, in reading order.</summary>
    public static IReadOnlyList<string> All(LocationFolder folder) => folder switch
    {
        LocationFolder.Codex => [LiveMonitor.DefaultCodexRoot, .. OrcaCodexHomes.Current().AccountFolders],
        LocationFolder.Antigravity => [.. LiveMonitor.AutomaticAntigravityRoots.Select(root => root.Path)],
        LocationFolder.WorkBuddy => [LiveMonitor.DefaultWorkBuddyFolder],
        LocationFolder.WorkBuddyAi => [LiveMonitor.DefaultWorkBuddyAiFolder],
        LocationFolder.Devin => [LiveMonitor.DefaultDevinRoot],
        LocationFolder.Qoder => LiveMonitor.DefaultQoderRoots,
        LocationFolder.OpenBitFun => LiveMonitor.DefaultOpenBitFunRoots,
        _ => LocationRoots.Automatic(folder),
    };

    /// <summary>
    /// What the automatic entry's row names (DESIGN 5): Codex its default root and each <c>codex-accounts</c> folder of Orca found, one
    /// line for all its accounts, although OpenClaw's Codex homes are read too; omp only its default root although profiles are read
    /// too; Pi its default root and PI-Desktop's sessions folder, those found, or the default root when neither is, although Pi's custom
    /// session folder is read too; MiniMax Code its data folder although its profile folders are read too; Antigravity the stores and
    /// Orca session folders found, or the three native stores when none is; OpenClaw the state folders found, or the default one when
    /// none is; every other source all of its defaults.
    /// </summary>
    public static IReadOnlyList<string> Shown(LocationFolder folder)
    {
        switch (folder)
        {
            case LocationFolder.Omp:
                return [LiveMonitor.DefaultOmpRoot];
            case LocationFolder.Pi:
            {
                string[] roots = [LiveMonitor.DefaultPiRoot, LiveMonitor.DefaultPiDesktopRoot];
                var found = roots.Where(root => IsReadable(folder, root)).ToList();
                return found.Count > 0 ? found : roots[..1];
            }

            case LocationFolder.MinimaxCode:
                return [.. All(folder).Take(1)];
            case LocationFolder.Antigravity:
            {
                var found = All(folder).Where(root => IsReadable(folder, root)).ToList();
                return found.Count > 0 ? found : [.. LiveMonitor.DefaultAntigravityStores.Take(Antigravity.AntigravityPaths.StoreNames.Length)];
            }

            case LocationFolder.OpenClaw:
            {
                var found = All(folder).Where(root => IsReadable(folder, root)).ToList();
                return found.Count > 0 ? found : [LiveMonitor.DefaultOpenClawRoot];
            }

            default:
                return All(folder);
        }
    }

    /// <summary>
    /// A location of the folder exists and is read: a folder (OpenCode, ZCode and OpenClaw also a database file); an Antigravity
    /// <c>*-backup</c> store never is (METRICS 4.8); a Devin folder only while it holds the CLI's database (METRICS 4.17), a Qoder
    /// IDE folder only while it holds the chat database (METRICS 4.18), a MiniMax Code folder only while it names a runtime database
    /// (METRICS 4.24), an Alma folder only while it holds the chat database (METRICS 4.25), a CodeBuddy Code config folder only while
    /// it holds <c>projects</c> (the CodeBuddy IDE keeps settings there too, METRICS 4.20), an OpenBitFun folder only while it is a
    /// ledger or a home (the automatic home while it exists, METRICS 4.21), a Command Code config folder only while it holds
    /// <c>projects</c> (DESIGN 5).
    /// </summary>
    public static bool IsReadable(LocationFolder folder, string path)
    {
        if (string.IsNullOrEmpty(path) || (folder == LocationFolder.Antigravity && Antigravity.AntigravityPaths.IsBackupStore(path)))
        {
            return false;
        }

        if (folder == LocationFolder.Devin)
        {
            // The automatic entry's database may have any name ($CHISEL_SESSION_DB).
            var automatic = Devin.DevinRoot.Database(LiveMonitor.DefaultDevinDatabase);
            return Devin.DevinPaths.DatabaseOf(path) is not null
                || (string.Equals(path, automatic.DisplayFolder, StringComparison.OrdinalIgnoreCase) && automatic.DatabaseNow is not null);
        }

        if (folder == LocationFolder.Qoder)
        {
            return Qoder.QoderPaths.DatabaseOf(path) is not null;
        }

        if (folder == LocationFolder.MinimaxCode)
        {
            return MinimaxCode.MinimaxCodePaths.DatabaseOf(path) is not null;
        }

        if (folder == LocationFolder.Alma)
        {
            return Alma.AlmaPaths.DatabaseOf(path) is not null;
        }

        if (folder is LocationFolder.CodeBuddyCode or LocationFolder.CommandCode)
        {
            path = LocationRoots.User(folder, path);
        }

        if (folder == LocationFolder.OpenBitFun)
        {
            var root = OpenBitFun.OpenBitFunRoot.Location(path);
            return root.LedgerNow is not null || root.HomeNow is not null
                || (string.Equals(path, LiveMonitor.DefaultOpenBitFunHome, StringComparison.OrdinalIgnoreCase)
                    && OpenBitFun.OpenBitFunRoot.Home(path).HomeNow is not null);
        }

        try
        {
            return Directory.Exists(path) || (AcceptsFile(folder) && File.Exists(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The folder or file exists at all (Show in File Explorer works for it); a Devin, Qoder IDE, MiniMax Code or Alma folder holds the
    /// database.
    /// </summary>
    public static bool Exists(LocationFolder folder, string path)
    {
        if (folder is LocationFolder.Devin or LocationFolder.Qoder or LocationFolder.MinimaxCode or LocationFolder.Alma)
        {
            return IsReadable(folder, path);
        }

        try
        {
            return !string.IsNullOrEmpty(path) && (Directory.Exists(path) || (AcceptsFile(folder) && File.Exists(path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>A user location of these sources may name a database file instead of its folder (METRICS 2 table).</summary>
    public static bool AcceptsFile(LocationFolder folder) =>
        folder is LocationFolder.OpenCode or LocationFolder.ZCode or LocationFolder.OpenClaw;
}
