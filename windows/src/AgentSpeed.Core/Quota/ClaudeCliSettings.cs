using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentSpeed.Core.Quota;

/// <summary>The bridge's state as the settings file shows it (QUOTAS 5.4).</summary>
public enum ClaudeCliBridgeStatus
{
    Off,
    Waiting,
    Ok,
    Replaced,
    Unreadable,
    Failed,
}

/// <summary>
/// Turning the bridge on: the new settings text (null leaves the file alone) and the sidecar to keep, as its JSON text
/// (<c>{"version": 1}</c>, or with the <c>statusLine</c> it restores). While the line was already ours, the sidecar read
/// comes back as the same text, so nothing new is written.
/// </summary>
internal sealed record ClaudeCliOn(ClaudeCliBridgeStatus Status, string? Settings, string? Previous);

/// <summary>
/// The edits of Claude Code's settings file (QUOTAS 5.2–5.4), as pure text transforms: members keep their order,
/// <c>statusLine</c> is replaced where it was or appended last, two-space indentation and a final newline. A file is read
/// with <see cref="JsonDocument"/> and written with <see cref="Utf8JsonWriter"/> as it streams, so nothing reflects.
/// </summary>
internal static class ClaudeCliSettings
{
    private const string Line = "statusLine";

    /// <summary>The settings files' formatting: two-space indentation, LF newlines, only the required escapes.</summary>
    private static readonly JsonWriterOptions Writer = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>macOS and Linux: the path in single quotes, <c>'</c> written as <c>'\''</c>.</summary>
    public static string PosixCommand(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Windows: the path with <c>/</c> separators in double quotes.</summary>
    public static string WindowsCommand(string path) => "\"" + path.Replace('\\', '/') + "\"";

    /// <summary>
    /// 5.2: unless the current <c>statusLine</c> is already ours, the sidecar keeps it (or none); the new value runs the helper
    /// and keeps the previous line's numeric <c>padding</c>.
    /// </summary>
    public static ClaudeCliOn On(string? text, string command, string? previousSidecar)
    {
        using var settings = Read(text);
        if (text is not null && settings is null)
        {
            return new ClaudeCliOn(ClaudeCliBridgeStatus.Unreadable, null, previousSidecar);
        }

        JsonElement? existing = settings is not null && settings.RootElement.TryGetProperty(Line, out var current) ? current : null;
        var ours = IsOurs(existing);
        using var sidecar = ours ? Read(previousSidecar) : null;
        JsonElement? old = !ours ? existing : sidecar is not null && sidecar.RootElement.TryGetProperty(Line, out var saved) ? saved : null;
        if (!ours)
            previousSidecar = Sidecar(existing);

        return new ClaudeCliOn(ClaudeCliBridgeStatus.Ok, Rewrite(settings, writer =>
        {
            writer.WritePropertyName(Line);
            writer.WriteStartObject();
            writer.WriteString("type", "command");
            writer.WriteString("command", command);
            if (old is { ValueKind: JsonValueKind.Object } line && line.TryGetProperty("padding"u8, out var padding)
                && padding.ValueKind == JsonValueKind.Number)
            {
                writer.WritePropertyName("padding");
                padding.WriteTo(writer);
            }

            writer.WriteEndObject();
        }), previousSidecar);
    }

    /// <summary>5.3: while the value is still ours, the sidecar's previous one goes back (or the member goes); null leaves the file alone.</summary>
    public static string? Off(string? text, string? previous)
    {
        using var settings = Read(text);
        if (settings is null || !settings.RootElement.TryGetProperty(Line, out var current) || !IsOurs(current))
        {
            return null;
        }

        using var sidecar = Read(previous);
        return Rewrite(settings, sidecar is not null && sidecar.RootElement.TryGetProperty(Line, out var line) ? writer =>
        {
            writer.WritePropertyName(Line);
            line.WriteTo(writer);
        } : null);
    }

    /// <summary>5.4: ours with or without a quota file, replaced, or unreadable.</summary>
    public static ClaudeCliBridgeStatus Status(string? text, bool hasQuotaFile)
    {
        using var settings = Read(text);
        if (text is not null && settings is null)
        {
            return ClaudeCliBridgeStatus.Unreadable;
        }

        return settings is not null && settings.RootElement.TryGetProperty(Line, out var line) && IsOurs(line)
            ? (hasQuotaFile ? ClaudeCliBridgeStatus.Ok : ClaudeCliBridgeStatus.Waiting)
            : ClaudeCliBridgeStatus.Replaced;
    }

    /// <summary>A <c>statusLine</c> object of type <c>command</c> whose command contains <c>agent-speed-statusline</c>.</summary>
    private static bool IsOurs(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } line && line.TryGetProperty("type"u8, out var type)
        && type.ValueKind == JsonValueKind.String && type.ValueEquals("command"u8)
        && line.TryGetProperty("command"u8, out var command) && command.ValueKind == JsonValueKind.String
        && command.GetString()!.Contains(ClaudeCliQuota.HelperName, StringComparison.Ordinal);

    /// <summary>The sidecar file's text: <c>{"version": 1, "statusLine": &lt;line&gt;}</c>, or <c>{"version": 1}</c> without one.</summary>
    private static string Sidecar(JsonElement? line) => WriteObject(writer =>
    {
        writer.WriteNumber("version", 1);
        if (line is { } value)
        {
            writer.WritePropertyName(Line);
            value.WriteTo(writer);
        }
    });

    private static string Rewrite(JsonDocument? settings, Action<Utf8JsonWriter>? statusLine) => WriteObject(writer =>
    {
        // Keep the position of the last statusLine. Remove all earlier copies.
        if (settings is null)
        {
            statusLine?.Invoke(writer);
            return;
        }

        var members = settings.RootElement.EnumerateObject();
        var remaining = members.Count(member => member.NameEquals("statusLine"u8));
        foreach (var member in members)
        {
            if (!member.NameEquals("statusLine"u8))
                member.WriteTo(writer);
            else if (--remaining == 0)
            {
                statusLine?.Invoke(writer);
                statusLine = null;
            }
        }
        statusLine?.Invoke(writer);
    });

    private static string WriteObject(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, Writer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    /// <summary>The object a JSON text holds; null without a text (a missing settings file reads as <c>{}</c>) or for one that is not a JSON object.</summary>
    private static JsonDocument? Read(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 256 });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
