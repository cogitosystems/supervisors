using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Setup;

// The last line of Setup's logs --latest (launcher contract 2.8, ADR-0097): UTF-8 JSON (machine-logs), compressed with
// Brotli, in standard base64 with padding. Decompression is bounded, so that a line can't make the supervisor hold more
// than MaxDecoded; anything that isn't such a line is a FormatException, which the read answers failed.
public static partial class MachineLogsLine
{
    // The most a line may decompress to.
    public const int MaxDecoded = 4 * 1024 * 1024;

    // The last line of the output that is base64, or none.
    public static string? Find(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.LastOrDefault(line => line.Length % 4 == 0 && Base64().IsMatch(line));
    }

    public static MachineLogs Decode(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(line);
        }
        catch (FormatException)
        {
            throw new FormatException("it isn't base64");
        }

        var json = Decompress(compressed);
        Line? read;
        try
        {
            read = JsonSerializer.Deserialize(json, MachineLogsJsonContext.Default.Line);
        }
        catch (JsonException exception)
        {
            throw new FormatException($"it isn't the JSON of machine-logs ({exception.Message})");
        }

        if (read is not { Entries: { } entries } || entries.Any(entry => entry is null || entry.Log is null || entry.Text is null))
        {
            throw new FormatException("it isn't the JSON of machine-logs: entries, each with its log and text, are missing");
        }

        return MachineLogs.Done(entries, [.. (read.Missing ?? []).Where(missing => missing is not null)]);
    }

    // The line Setup writes for that JSON: what a stand-in Setup answers.
    public static string Encode(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(System.Text.Encoding.UTF8.GetBytes(json));
        }

        return Convert.ToBase64String(output.ToArray());
    }

    private static byte[] Decompress(byte[] compressed)
    {
        using var decoder = new BrotliDecoder();
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        ReadOnlySpan<byte> source = compressed;
        while (true)
        {
            var status = decoder.Decompress(source, buffer, out var consumed, out var written);
            source = source[consumed..];
            if (output.Length + written > MaxDecoded)
            {
                throw new FormatException($"it decompresses to more than {MaxDecoded / (1024 * 1024)} MiB");
            }

            output.Write(buffer, 0, written);
            switch (status)
            {
                case System.Buffers.OperationStatus.Done:
                    return output.ToArray();
                case System.Buffers.OperationStatus.DestinationTooSmall:
                    continue;
                case System.Buffers.OperationStatus.NeedMoreData:
                    throw new FormatException("it isn't Brotli: it ends before its stream does");
                default:
                    throw new FormatException("it isn't Brotli");
            }
        }
    }

    [GeneratedRegex("^[A-Za-z0-9+/]+={0,2}$")]
    private static partial Regex Base64();

    internal sealed record Line(IReadOnlyList<LogEntry>? Entries, IReadOnlyList<string>? Missing);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(MachineLogsLine.Line))]
internal sealed partial class MachineLogsJsonContext : JsonSerializerContext;
