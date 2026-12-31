using AgentSpeed.Core.IO.Sqlite;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// An Alma <c>chat_threads.db</c> written the way its server does (the columns of commit 6cfdd3ed that count): an op inserted as
/// <c>running</c>, one step per finished request, the op's totals beside them. A WAL is never checkpointed while the database is open.
/// </summary>
internal sealed class AlmaChatDatabase : IDisposable
{
    public const string Model = "p1:claude-opus-5-6";

    private const string Counts =
        "input_tokens INTEGER NOT NULL DEFAULT 0, output_tokens INTEGER NOT NULL DEFAULT 0, cached_input_tokens INTEGER NOT NULL DEFAULT 0, " +
        "cache_write_input_tokens INTEGER NOT NULL DEFAULT 0, reasoning_tokens INTEGER NOT NULL DEFAULT 0";

    private readonly SqliteConnection _connection;

    public AlmaChatDatabase(string folder, bool wal = true)
    {
        Path = System.IO.Path.Combine(folder, "chat_threads.db");
        Directory.CreateDirectory(folder);
        _connection = SqliteConnection.Open(Path, SqliteOpenMode.ReadWriteCreate);
        if (wal)
        {
            _connection.Execute("PRAGMA journal_mode=WAL");
            _connection.Execute("PRAGMA wal_autocheckpoint=0");
        }

        _connection.Execute($"""
            CREATE TABLE agent_op_traces (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL,
                surface TEXT NOT NULL DEFAULT 'chat', model TEXT, provider_id TEXT, status TEXT NOT NULL DEFAULT 'running',
                step_count INTEGER NOT NULL DEFAULT 0, {Counts}, started_at TEXT NOT NULL, ended_at TEXT, updated_at TEXT NOT NULL);
            CREATE TABLE agent_op_trace_steps (id TEXT PRIMARY KEY, op_id TEXT NOT NULL, step_type TEXT NOT NULL, {Counts},
                duration_ms INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
            CREATE TABLE aux_usage_records (id TEXT PRIMARY KEY, purpose TEXT NOT NULL, model TEXT, thread_id TEXT, {Counts},
                timestamp TEXT NOT NULL);
            CREATE TABLE usage_records (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL, model TEXT, {Counts},
                timestamp TEXT NOT NULL, created_at TEXT NOT NULL);
            CREATE TABLE providers (id TEXT PRIMARY KEY, type TEXT NOT NULL, api_key TEXT NOT NULL);
            CREATE TABLE workspaces (id TEXT PRIMARY KEY, path TEXT NOT NULL, is_temporary INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE chat_threads (id TEXT PRIMARY KEY, title TEXT NOT NULL, metadata TEXT, workspace_id TEXT);
            INSERT INTO providers VALUES ('p1', 'anthropic', '(never read)'), ('p2', 'acp', '(never read)');
            INSERT INTO workspaces(id, path) VALUES ('w1', '/w/atlas');
            """);
    }

    public string Path { get; }

    public void Thread(string id, string metadata = "{}")
    {
        using var insert = _connection.Prepare("INSERT INTO chat_threads VALUES (?1, '(title, never read)', ?2, 'w1')");
        insert.Bind(1, id).Bind(2, metadata).Run();
    }

    public void Op(string message, string thread, long startedMs, string surface = "chat", string model = Model, string provider = "p1")
    {
        using var insert = _connection.Prepare(
            "INSERT INTO agent_op_traces(id, message_id, thread_id, surface, model, provider_id, started_at, updated_at) " +
            "VALUES ('op_' || ?1, ?1, ?2, ?3, ?4, ?5, ?6, ?6)");
        insert.Bind(1, message).Bind(2, thread).Bind(3, surface).Bind(4, model).Bind(5, provider).Bind(6, Ts.Iso(startedMs)).Run();
    }

    /// <summary>A finished request: its row <c>op_&lt;message&gt;__&lt;number&gt;</c> and the op's running totals.</summary>
    public void Step(string message, int number, long createdMs, long input = 1_000, long output = 100, long durationMs = 2_000,
        string type = "call_llm")
    {
        using var insert = _connection.Prepare(
            "INSERT INTO agent_op_trace_steps(id, op_id, step_type, input_tokens, output_tokens, duration_ms, created_at) " +
            "VALUES ('op_' || ?1 || '__' || ?2, 'op_' || ?1, ?3, ?4, ?5, ?6, ?7)");
        insert.Bind(1, message).Bind(2, number).Bind(3, type).Bind(4, input).Bind(5, output).Bind(6, durationMs).Bind(7, Ts.Iso(createdMs)).Run();
        using var update = _connection.Prepare(
            "UPDATE agent_op_traces SET step_count = step_count + 1, input_tokens = input_tokens + ?2, output_tokens = output_tokens + ?3, " +
            "updated_at = ?4 WHERE id = 'op_' || ?1");
        update.Bind(1, message).Bind(2, input).Bind(3, output).Bind(4, Ts.Iso(createdMs)).Run();
    }

    public void End(string message, string status, long endedMs)
    {
        using var update = _connection.Prepare("UPDATE agent_op_traces SET status = ?2, ended_at = ?3, updated_at = ?3 WHERE id = 'op_' || ?1");
        update.Bind(1, message).Bind(2, status).Bind(3, Ts.Iso(endedMs)).Run();
    }

    /// <summary>The usage row of a reply, with the totals of its turn.</summary>
    public void Reply(string message, string thread, long ms, long input, long output)
    {
        using var insert = _connection.Prepare(
            "INSERT INTO usage_records(id, message_id, thread_id, model, input_tokens, output_tokens, timestamp, created_at) " +
            "VALUES ('usage_' || ?1, ?1, ?2, ?3, ?4, ?5, ?6, ?6)");
        insert.Bind(1, message).Bind(2, thread).Bind(3, Model).Bind(4, input).Bind(5, output).Bind(6, Ts.Iso(ms)).Run();
    }

    public void Aux(string id, long ms, long input, long output, string purpose = "tool", string? thread = null)
    {
        using var insert = _connection.Prepare(
            "INSERT INTO aux_usage_records(id, purpose, model, thread_id, input_tokens, output_tokens, timestamp) " +
            "VALUES (?1, ?2, 'p1:claude-haiku-5-5', ?3, ?4, ?5, ?6)");
        insert.Bind(1, id).Bind(2, purpose).Bind(3, thread).Bind(4, input).Bind(5, output).Bind(6, Ts.Iso(ms)).Run();
    }

    public void Execute(string sql) => _connection.Execute(sql);

    public void Dispose() => _connection.Dispose();
}
