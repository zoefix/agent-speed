using System.Text.Json;
using AgentSpeed.Core.Harnesses;
using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.Pi;

/// <summary>
/// Where PI-Desktop keeps its sessions (METRICS 4.13 <i>PI-Desktop</i>): <c>&lt;data&gt;/sessions/&lt;session id&gt;.jsonl</c> with
/// <c>pi.sqlite</c> beside that folder. <c>&lt;data&gt;</c> is <c>%PI_DESKTOP_DATA_DIR%</c>, else the folder the user moved it to,
/// else <c>~/.pi-desktop</c>. Read, never written.
/// </summary>
internal static class PiDesktopPaths
{
    public const string DatabaseName = "pi.sqlite";

    /// <summary>The discarded answers of old versions, <c>&lt;session id&gt;.revisions.jsonl</c>: never a session.</summary>
    public const string RetiredSuffix = ".revisions.jsonl";

    /// <summary>The project of a session without one.</summary>
    public const string NoProject = "pi-desktop";

    private const string SessionsFolder = "sessions";
    private const string DataVariable = "PI_DESKTOP_DATA_DIR";

    /// <summary>The automatic root of this machine, from the process environment and the relocation pointer.</summary>
    public static string AutomaticRoot() => AutomaticRoot(
        Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string AutomaticRoot(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        using var pointer = ConfigFile.Json(PointerPath(environment, windows, macOS, home));
        var data = DataFolder(environment, windows, home, pointer?.RootElement ?? default);
        return LocationPaths.Normalized(LocationPaths.Join(windows, data, SessionsFolder));
    }

    /// <summary>The relocation pointer, written when the user moves the data; the folder it leaves stays behind as a backup.</summary>
    public static string PointerPath(Func<string, string?> environment, bool windows, bool macOS, string home) => LocationPaths.Join(
        windows, LocationPaths.Join(windows, LocationPaths.ElectronData(environment, windows, macOS, home), "PI-Desktop"), "storage-location.json");

    /// <summary>
    /// The data folder in force: the variable when it is an absolute path (a relative one depends on PI-Desktop's own working
    /// folder), else the pointer's <c>roots.data</c> when that is one, else <c>~/.pi-desktop</c>.
    /// </summary>
    /// <param name="pointer">The pointer's document; undefined without one.</param>
    public static string DataFolder(Func<string, string?> environment, bool windows, string home, JsonElement pointer)
    {
        if (environment(DataVariable)?.Trim() is { Length: > 0 } chosen && LocationPaths.IsAbsolute(chosen, windows))
        {
            return chosen;
        }

        return Moved(pointer, windows) ?? LocationPaths.Join(windows, home, ".pi-desktop");
    }

    /// <summary>What a user location names: a folder that holds <c>pi.sqlite</c> is a data folder, any other is itself the root.</summary>
    public static string RootOf(string location) =>
        LocationPaths.IsRegularFile(Path.Combine(location, DatabaseName)) ? Path.Combine(location, SessionsFolder) : location;

    /// <summary>The database of a transcript, in the folder that holds the transcript's folder; empty when there is none.</summary>
    public static string DatabaseOf(string transcript) =>
        Path.GetDirectoryName(Path.GetDirectoryName(transcript)) is { Length: > 0 } data ? Path.Combine(data, DatabaseName) : string.Empty;

    /// <summary>The session a transcript belongs to: its file name without <c>.jsonl</c>.</summary>
    public static string SessionId(string transcript) => Path.GetFileNameWithoutExtension(transcript);

    private static string? Moved(JsonElement pointer, bool windows)
    {
        try
        {
            return HarnessJson.String(HarnessJson.Get(pointer, "roots"), "data") is { } folder && LocationPaths.IsAbsolute(folder, windows)
                ? folder
                : null;
        }
        catch (InvalidOperationException)
        {
            // An escape that does not decode names no folder.
            return null;
        }
    }
}
