using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Pi;

/// <summary>What <c>pi.sqlite</c> says of a session: its project's name and its current effort (METRICS 4.13 <i>Metadata</i>).</summary>
/// <param name="Project">The last part of the project's path; null for a session without a project.</param>
/// <param name="Modes">The session's selected thinking level as a session-current fact (EXECUTION-MODES).</param>
internal sealed record PiDesktopSession(string? Project, ExecutionModes Modes)
{
    public static PiDesktopSession None { get; } = new(null, ExecutionModes.Empty);
}

/// <summary>
/// PI-Desktop's database, asked only these two questions: it also holds titles and a usage ledger. Each answer stands on its own, so
/// a table or column that is missing leaves the other one.
/// </summary>
internal sealed class PiDesktopStore(string path) : SessionStore<PiDesktopSession>(path, Read, PiDesktopSession.None)
{
    private const string ProjectSql = "SELECT p.path FROM sessions s JOIN projects p ON p.id = s.project_id WHERE s.id = ?";
    private const string LevelSql = "SELECT thinking_level FROM sessions WHERE id = ?";

    private static PiDesktopSession Read(SqliteConnection connection, string session)
    {
        var project = Text(connection, ProjectSql, session) is { } folder ? PathText.Basename(folder) : string.Empty;

        // `omit` is the provider's own default: no level.
        var level = Text(connection, LevelSql, session) is { } raw && raw != "omit" ? raw : null;
        return new PiDesktopSession(project.Length > 0 ? project : null,
            ExecutionModes.Of(ExecutionModeNative.Effort(level, ExecutionModeEvidence.Selected, ExecutionModeScope.Session)));
    }

    private static string? Text(SqliteConnection connection, string sql, string session)
    {
        try
        {
            return SessionStore.Text(connection, sql, session);
        }
        catch (SqliteException e) when (!e.IsBusy)
        {
            return null;
        }
    }
}
