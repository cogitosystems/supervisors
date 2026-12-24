using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

// One ask for logs, as logs/take gives it (protocol 1.15, ADR-0098): its id, its scope (harness or machine today, open so
// that a later one still parses), the harness with the scope harness, and the machine.
public sealed record LogsAsk(string Id, string Scope, string? Harness, string? Machine);

// One log entry, as Setup's logs --latest writes it (launcher contract 2.8, ADR-0097) and an answer carries it.
public sealed record LogEntry(DateTimeOffset Time, string? Level, string? Source, string Log, string Text, bool Cut);

// The answer to one ask (protocol 1.15): its outcome, a message for people on every outcome but done, and with done the
// entries and the logs missing; the null ones are left out.
public sealed record LogsAnswer(string Id, string Outcome, string? Message, IReadOnlyList<LogEntry>? Entries, IReadOnlyList<string>? Missing);

// How the platform took an answer (protocol 1.15, ADR-0098).
public enum LogsOutcome
{
    // Held (204).
    Held,

    // Not asked of this supervisor, or expired (404): dropped.
    Gone,

    // Over 256 KiB (413): sent once more with the oldest half of its entries left out.
    TooLarge,

    // The body, the signature, the clock or the supervisor was refused (400, 401, 403, 409, or any other 4xx).
    Refused,

    // The platform could not be reached, or failed (5xx).
    Unreachable,
}

internal sealed record LogsAsks(IReadOnlyList<LogsAsk>? Asks);

// The logs' bodies: snake_case, nulls left out, and text written without escaping what JSON doesn't require, so that an
// answer measured against 256 KiB isn't inflated past it.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LogsAnswer))]
[JsonSerializable(typeof(LogsAsks))]
[JsonSerializable(typeof(LogEntry))]
internal sealed partial class LogsJsonContext : JsonSerializerContext
{
    public static LogsJsonContext Relaxed { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}

public sealed partial class ConnectionClient
{
    // The largest body the platform takes (protocol/signing.md): an answer is cut to it.
    public const int MaxLogsBody = 256 * 1024;

    // An answer's body, exactly as SendLogsAsync sends it.
    public static byte[] LogsBody(LogsAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return JsonSerializer.SerializeToUtf8Bytes(answer, LogsJsonContext.Relaxed.LogsAnswer);
    }

    // An entry's size in an answer's body, as LogsBody writes it.
    public static int LogEntrySize(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return JsonSerializer.SerializeToUtf8Bytes(entry, LogsJsonContext.Relaxed.LogEntry).Length;
    }

    // Takes the logs asked of this supervisor, signed for cogito2-logs-take (protocol 1.15): each ask is given once. Null
    // for any answer but 200 with asks, and when the platform can't be reached: the next logs or ready takes again.
    public async Task<IReadOnlyList<LogsAsk>?> TakeLogsAsync(string nodeId, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post, $"{this.segment}/{nodeId}/logs/take", Purposes.LogsTake, null, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return null;
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            try
            {
                var taken = await response.Content.ReadFromJsonAsync(LogsJsonContext.Default.LogsAsks, cancellationToken);
                return taken?.Asks is { } asks ? [.. asks.Where(ask => ask is { Id: not null, Scope: not null })] : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    // Sends the answer to one ask, signed for cogito2-logs (protocol 1.15). What to do with the answer is the caller's.
    public async Task<LogsOutcome> SendLogsAsync(string nodeId, LogsAnswer answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post, $"{this.segment}/{nodeId}/logs", Purposes.Logs, LogsBody(answer), HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return LogsOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return LogsOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? LogsOutcome.Held
                : response.StatusCode switch
                {
                    HttpStatusCode.NotFound => LogsOutcome.Gone,
                    HttpStatusCode.RequestEntityTooLarge => LogsOutcome.TooLarge,
                    >= HttpStatusCode.InternalServerError => LogsOutcome.Unreachable,
                    _ => LogsOutcome.Refused,
                };
        }
    }
}
