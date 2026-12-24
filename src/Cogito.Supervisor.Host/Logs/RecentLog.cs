using System.Globalization;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Connection;
using Serilog;
using Serilog.Formatting.Json;

namespace Cogito.Supervisor.Host.Logs;

// The supervisor's own recent log (feature 0089, ADR-0099): what SupervisorProgram's second sink writes, whatever Log says,
// as Serilog's JsonFormatter lines in <logs>/recent/supervisor*.json, rolled at 1 MiB and 10 kept, read back newest first
// when the platform asks for the scope supervisor (ADR-0100). Only this folder is read: an ask names no path.
public sealed class RecentLog(string logsDirectory)
{
    // a file's size before the sink rolls to the next, and how many it keeps: 10 MiB in all
    public const long FileBytes = 1024 * 1024;

    public const int Files = 10;

    // an entry's text at most, its first 16 KiB kept (R2)
    public const int MaxTextBytes = 16 * 1024;

    // what a read gathers at most, leaving room in a 256 KiB answer for redaction to lengthen it (R3)
    public const int ReadBytes = 240 * 1024;

    public const string Log = "supervisor";

    private const string Folder = "recent";

    private const string Pattern = "supervisor*.json";

    public static string PathIn(string logsDirectory) => Path.Combine(logsDirectory, Folder, "supervisor.json");

    // The second sink, beside whatever Log chose (R1): every line at the logger's levels, as one JSON object.
    public static LoggerConfiguration Writing(LoggerConfiguration configuration, string logsDirectory)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.WriteTo.File(
            new JsonFormatter(renderMessage: true, formatProvider: CultureInfo.InvariantCulture),
            PathIn(logsDirectory),
            fileSizeLimitBytes: FileBytes,
            rollOnFileSizeLimit: true,
            retainedFileCountLimit: Files);
    }

    // The latest entries that fit maxBytes, as an answer measures them, oldest first: newest file and newest line first,
    // sharing each file with the sink, a line that doesn't parse skipped. No folder, or no files, is no entries. Throws
    // IOException or UnauthorizedAccessException for a folder or file that can't be read.
    public IReadOnlyList<LogEntry> Latest(int maxBytes)
    {
        var folder = Path.Combine(logsDirectory, Folder);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var files = new DirectoryInfo(folder).GetFiles(Pattern)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal);

        var newestFirst = new List<LogEntry>();
        var size = 0;
        foreach (var file in files)
        {
            var lines = Lines(file.FullName);
            for (var at = lines.Count - 1; at >= 0; at--)
            {
                if (Parse(lines[at]) is not { } entry)
                {
                    continue;
                }

                // each entry's share of an answer's body, with its comma
                var entrySize = ConnectionClient.LogEntrySize(entry) + 1;
                if (size + entrySize > maxBytes)
                {
                    newestFirst.Reverse();
                    return newestFirst;
                }

                size += entrySize;
                newestFirst.Add(entry);
            }
        }

        newestFirst.Reverse();
        return newestFirst;
    }

    // One line of the sink's, as an entry (R2); null for a line that doesn't parse, as one being written or cut by a crash.
    internal static LogEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("Timestamp", out var timestamp)
                || timestamp.ValueKind != JsonValueKind.String
                || !timestamp.TryGetDateTimeOffset(out var time))
            {
                return null;
            }

            var message = StringOf(root, "RenderedMessage") ?? StringOf(root, "MessageTemplate") ?? string.Empty;
            var text = StringOf(root, "Exception") is { } exception ? message + "\n" + exception : message;
            var source = root.TryGetProperty("Properties", out var properties) && properties.ValueKind == JsonValueKind.Object
                ? StringOf(properties, "SourceContext")
                : null;
            var kept = First(text, MaxTextBytes);

            return new LogEntry(time, LevelOf(StringOf(root, "Level")), source, Log, kept, kept.Length < text.Length);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Serilog's level as the protocol names it: Verbose and Debug are debug; the formatter always writes one.
    private static string? LevelOf(string? level) =>
        level switch
        {
            "Verbose" or "Debug" => "debug",
            "Information" => "information",
            "Warning" => "warning",
            "Error" => "error",
            "Fatal" => "fatal",
            _ => null,
        };

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The start of text that is at most maxBytes of UTF-8, ending at a character's boundary.
    private static string First(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var bytes = 0;
        var end = 0;
        while (end < text.Length)
        {
            var width = end + 1 < text.Length && char.IsSurrogatePair(text[end], text[end + 1]) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(end, width));
            if (bytes + size > maxBytes)
            {
                break;
            }

            bytes += size;
            end += width;
        }

        return text[..end];
    }

    // A file's lines, read while the sink may be writing it or deleting it.
    private static List<string> Lines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }
}
