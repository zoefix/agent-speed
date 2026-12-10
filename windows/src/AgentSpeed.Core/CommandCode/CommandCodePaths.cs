using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.CommandCode;

/// <summary>
/// Where Command Code writes its transcripts (METRICS 2, 4.22): <c>&lt;home&gt;/.commandcode/projects</c>, with <c>&lt;home&gt;</c> =
/// <c>$HOME</c> when it is not blank, on every platform (Command Code takes <c>HOME ?? USERPROFILE</c>), else the user profile;
/// nothing else moves the folder. Transcripts are <c>&lt;folder&gt;/&lt;session id&gt;.jsonl</c>, one folder per working directory.
/// </summary>
internal static class CommandCodePaths
{
    public const string HomeVariable = "HOME";
    public const string TranscriptExtension = ".jsonl";

    private const string ConfigFolder = ".commandcode";
    private const string ProjectsFolder = "projects";

    /// <summary>The automatic root of this process's environment.</summary>
    public static string AutomaticRoot() => AutomaticRoot(
        Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Pure string rules of the given platform.</summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static string AutomaticRoot(Func<string, string?> environment, bool windows, string home)
    {
        var folder = environment(HomeVariable) is { } value && !LocationPaths.IsBlank(value) ? value : home;
        return LocationPaths.Join(windows, LocationPaths.Join(windows, folder, ConfigFolder), ProjectsFolder);
    }

    /// <summary>A user location, a config folder or its <c>projects</c> folder, read as that <c>projects</c> folder.</summary>
    public static string RootOf(string location) => LocationPaths.ProjectsOf(location, OperatingSystem.IsWindows());

    /// <summary>
    /// A transcript's file name: <c>&lt;stem&gt;.jsonl</c> with a stem that is not empty and has no <c>.</c>, so the sidecars
    /// (<c>&lt;id&gt;.checkpoints.jsonl</c>, <c>&lt;id&gt;.prompts.jsonl</c>) and rewrite temps are not transcripts.
    /// </summary>
    public static bool IsTranscriptName(ReadOnlySpan<char> fileName) =>
        fileName.Length > TranscriptExtension.Length && fileName.EndsWith(TranscriptExtension, StringComparison.Ordinal)
        && !fileName[..^TranscriptExtension.Length].Contains('.');

    /// <summary>A project folder's name: not starting with <c>.</c>.</summary>
    public static bool IsProjectFolderName(ReadOnlySpan<char> folderName) => !folderName.IsEmpty && folderName[0] != '.';
}
