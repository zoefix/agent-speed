using System.Text.Json;
using AgentSpeed.Core.IO.Sqlite;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// A MiniMax Code <c>runtime-state.sqlite</c> written the way the runtime does (the tables of commit 83d6ef82, rows appended by
/// <c>id</c>, a finished step replacing its snapshot row in place), in WAL mode like the runtime keeps it.
/// </summary>
internal sealed class MinimaxRuntimeDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public MinimaxRuntimeDatabase(string dataFolder, bool ingress = true)
    {
        Path = System.IO.Path.Combine(dataFolder, "v2", "sqlite", "runtime-state.sqlite");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        _connection = SqliteConnection.Open(Path, SqliteOpenMode.ReadWriteCreate);
        _connection.Execute("PRAGMA journal_mode=WAL");
        _connection.Execute("""
            CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL, updated_at_ms INTEGER NOT NULL,
                "agent_name" TEXT, "session_kind" TEXT NOT NULL DEFAULT 'unknown', "parent_session_id" TEXT, "workspace_dir" TEXT,
                "title" TEXT, "extra_data_json" TEXT NOT NULL DEFAULT '{}');
            CREATE TABLE local_runtime_message_rows (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL, msg_id TEXT NOT NULL,
                role TEXT, turn_id TEXT, created_at_ms INTEGER NOT NULL, data_json TEXT NOT NULL, "source" TEXT, UNIQUE(session_id, msg_id));
            CREATE INDEX idx_local_runtime_message_rows_session_id ON local_runtime_message_rows(session_id, id);
            CREATE TABLE local_runtime_token_usage (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL, agent_name TEXT NOT NULL,
                framework_type TEXT NOT NULL, turn_id TEXT, model TEXT, ts INTEGER NOT NULL, input_tokens INTEGER NOT NULL,
                output_tokens INTEGER NOT NULL, reasoning_tokens INTEGER NOT NULL, cache_read_tokens INTEGER NOT NULL,
                cache_write_tokens INTEGER NOT NULL, cost_usd REAL, raw TEXT);
            """);
        if (ingress)
        {
            _connection.Execute("""
                CREATE TABLE local_runtime_turn_ingress (turn_id TEXT PRIMARY KEY, session_id TEXT NOT NULL, source TEXT NOT NULL,
                    input_json TEXT NOT NULL, status TEXT NOT NULL, accepted_at_ms INTEGER NOT NULL, completed_at_ms INTEGER);
                """);
        }
    }

    public string Path { get; }

    public void Session(string id, long updatedMs, string? workspace = "/w/atlas", string? parent = null, string? model = "minimax/MiniMax-M3")
    {
        using var insert = _connection.Prepare(
            "INSERT OR REPLACE INTO local_runtime_sessions(session_id, record_json, updated_at_ms, parent_session_id, workspace_dir, title, extra_data_json) " +
            "VALUES (?, '{}', ?, ?, ?, '(title)', ?)");
        insert.Bind(1, id).Bind(2, updatedMs).Bind(3, parent).Bind(4, workspace)
            .Bind(5, model is null ? "{}" : JsonSerializer.Serialize(new Dictionary<string, string> { ["effectiveModel"] = model })).Run();
    }

    public long User(string session, string msgId, string turn, long ms) =>
        Row(session, msgId, "user", turn, ms, """{"role":"user","msg_type":1,"msg_content":"(prompt)"}""");

    /// <summary>A finished step: its usage with both durations, and its tool calls (finished unless <paramref name="status"/> says).</summary>
    public long Step(string session, string msgId, string turn, long ms, long input, long output, long requestMs, long decodeMs,
        string[]? tools = null, int status = 2) =>
        Row(session, msgId, "assistant", turn, ms, StepJson(input, output, requestMs, decodeMs, tools, status));

    /// <summary>The snapshot of a step whose <c>run_code</c> runs: its tool calls and no usage.</summary>
    public long Pending(string session, string msgId, string turn, long ms) =>
        Row(session, msgId, "assistant", turn, ms,
            """{"role":"assistant","tool_calls":[{"tool_name":"run_code","tool_call_id":"call-run","tool_call_status":1,"tool_call_args":"{}"}]}""");

    /// <summary>The runtime's upsert of a finished step over its snapshot: same <c>id</c>, new time and data.</summary>
    public void Finish(long rowId, long ms, long input, long output, long requestMs, long decodeMs)
    {
        using var update = _connection.Prepare("UPDATE local_runtime_message_rows SET created_at_ms = ?, data_json = ? WHERE id = ?");
        update.Bind(1, ms).Bind(2, StepJson(input, output, requestMs, decodeMs, ["run_code:call-run"], 2)).Bind(3, rowId).Run();
    }

    public long Row(string session, string msgId, string? role, string? turn, long ms, string data)
    {
        using var insert = _connection.Prepare(
            "INSERT INTO local_runtime_message_rows(session_id, msg_id, role, turn_id, created_at_ms, data_json) VALUES (?, ?, ?, ?, ?, ?)");
        insert.Bind(1, session).Bind(2, msgId).Bind(3, role).Bind(4, turn).Bind(5, ms).Bind(6, data).Run();
        return _connection.LastInsertRowId;
    }

    public void Token(string session, string turn, long ts, long input, long output, string model = "minimax/MiniMax-M3")
    {
        using var insert = _connection.Prepare(
            "INSERT INTO local_runtime_token_usage(session_id, agent_name, framework_type, turn_id, model, ts, input_tokens, output_tokens, " +
            "reasoning_tokens, cache_read_tokens, cache_write_tokens) VALUES (?, 'mavis', 'pi-agent', ?, ?, ?, ?, ?, 0, 0, 0)");
        insert.Bind(1, session).Bind(2, turn).Bind(3, model).Bind(4, ts).Bind(5, input).Bind(6, output).Run();
    }

    public void Turn(string turn, string session, string status, long acceptedMs, long? completedMs = null)
    {
        using var insert = _connection.Prepare(
            "INSERT OR REPLACE INTO local_runtime_turn_ingress(turn_id, session_id, source, input_json, status, accepted_at_ms, completed_at_ms) " +
            "VALUES (?, ?, 'turn', '{}', ?, ?, ?)");
        insert.Bind(1, turn).Bind(2, session).Bind(3, status).Bind(4, acceptedMs);
        if (completedMs is { } completed)
        {
            insert.Bind(5, completed);
        }
        else
        {
            insert.Bind(5, (string?)null);
        }

        insert.Run();
    }

    public void Execute(string sql) => _connection.Execute(sql);

    public void Dispose() => _connection.Dispose();

    private static string StepJson(long input, long output, long requestMs, long decodeMs, string[]? tools, int status)
    {
        var calls = (tools ?? []).Select(tool => tool.Split(':')).Select(parts => new Dictionary<string, object>
        {
            ["tool_name"] = parts[0], ["tool_call_id"] = parts[1], ["tool_call_status"] = status, ["tool_call_args"] = "{\"path\":\"a.ts\"}",
        }).ToList();
        var data = new Dictionary<string, object>
        {
            ["role"] = "assistant",
            ["usage"] = new Dictionary<string, long>
            {
                ["input_tokens"] = input, ["output_tokens"] = output, ["request_duration_ms"] = requestMs, ["decode_duration_ms"] = decodeMs,
            },
        };
        if (calls.Count > 0)
        {
            data["tool_calls"] = calls;
        }

        return JsonSerializer.Serialize(data);
    }
}
