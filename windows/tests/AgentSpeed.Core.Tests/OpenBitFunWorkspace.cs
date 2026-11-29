using System.Globalization;
using System.Text;
using AgentSpeed.Core.OpenBitFun;

namespace AgentSpeed.Core.Tests;

/// <summary>An OpenBitFun user data folder and home below a test folder, with writers for ledger records, metadata and turn files.</summary>
internal sealed class OpenBitFunWorkspace(string root, long nowMs)
{
    public string User => Path.Combine(root, "user");

    public string Home => Path.Combine(root, "home");

    public string Ledger => Path.Combine(User, "data", "token_usage", "records");

    public string SessionFolder(string id) => Path.Combine(Home, "projects", "k1", "sessions", id);

    public void Session(string id, long active, (string Turn, string Status, long? End) lastTurn, string? parent = null, string? usage = null)
    {
        var relation = parent is null ? "" : $$""","sessionKind":"subagent","relationship":{"kind":"subagent","parentSessionId":"{{parent}}"}""";
        var end = lastTurn.End is { } at ? $",\"endTime\":{at}" : "";
        var context = usage is null ? "" : ",\"currentContextUsage\":" + usage;
        Write(Path.Combine(SessionFolder(id), "metadata.json"),
            $$"""{"sessionId":"{{id}}","workspacePath":"/Users/dev/nova","lastActiveAt":{{active}},"lastTurn":{"turnId":"{{lastTurn.Turn}}","status":"{{lastTurn.Status}}"{{end}}}{{relation}}{{context}}}""",
            active);
    }

    public void Turn(string session, int n, string turn, long start, (string Id, int Attempts, int Ttft, int Visible, int Stream) round)
    {
        Write(Path.Combine(SessionFolder(session), "turns", $"turn-{n:0000}.json"),
            $$"""{"turnId":"{{turn}}","startTime":{{start}},"status":"completed","modelRounds":[{"id":"{{round.Id}}","status":"completed","attemptCount":{{round.Attempts}},"ttftMs":{{round.Ttft}},"firstVisibleOutputMs":{{round.Visible}},"streamDurationMs":{{round.Stream}}}]}""",
            nowMs - 1_000);
    }

    public static string Record(string session, string round, string turn, long start, int input, int output)
    {
        var at = Ts.Iso(start);
        var context = $"\"version\":1,\"attemptId\":\"{round}:attempt:1\",\"attemptIndex\":1,\"roundId\":\"{round}\",\"startedAt\":\"{at}\","
            + "\"outcome\":\"completed\",\"requestedModel\":\"glm-4.6\",\"usageKnown\":true";
        return $"{{\"session_id\":\"{session}\",\"turn_id\":\"{turn}\",\"timestamp\":\"{at}\",\"input_tokens\":{input},\"output_tokens\":{output},"
            + "\"token_details\":{\"openbitfunModelRequest\":{" + context + "}}}";
    }

    public static string LedgerName(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json";

    /// <summary>Every record in the record file of its UTC date.</summary>
    public void WriteLedger(List<string> records, long modified)
    {
        foreach (var group in records.GroupBy(r => LedgerName(Ts.Ms(System.Text.Json.JsonDocument.Parse(r).RootElement.GetProperty("timestamp").GetString()!))))
        {
            Write(Path.Combine(Ledger, OpenBitFunPaths.RecordFolder, group.Key), "{\"records\":[" + string.Join(",", group) + "]}", modified);
        }
    }

    public static void Write(string path, string text, long modified)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddMilliseconds(modified));
    }

    /// <summary>A folder link, where this computer allows one.</summary>
    public static bool TryLinkFolder(string link, string target)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
