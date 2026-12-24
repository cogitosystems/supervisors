using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

// How the platform took a step (protocol 1.14, ADR-0093).
public enum StepOutcome
{
    // Recorded, or held already (204).
    Recorded,

    // No such attempt of this supervisor's, or a platform before 1.14 (404): nothing more is sent for the attempt.
    NoAttempt,

    // Too large (413): sent once more with less output.
    TooLarge,

    // The body, the signature, the clock or the supervisor was refused (400, 401, 403, 409, or any other 4xx).
    Refused,

    // The platform could not be reached, or failed (5xx).
    Unreachable,
}

// One step of an attempt as it is sent (protocol 1.14): the attempt (work, subject, epoch), the step's number in it, what
// was run and how it ended; the null ones are left out.
public sealed record Step(
    string Work,
    string Subject,
    int Epoch,
    int Number,
    string Kind,
    string Name,
    string? Arguments,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string Outcome,
    int? ExitCode,
    string? Output,
    bool Cut);

// A step's body: snake_case, nulls left out, and output written without escaping what JSON doesn't require, so that it
// isn't inflated past what was measured.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Step))]
internal sealed partial class StepJsonContext : JsonSerializerContext
{
    public static StepJsonContext Relaxed { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}

public sealed partial class ConnectionClient
{
    // Sends one step of an attempt, signed for cogito2-steps (protocol 1.14). The answer never affects the work: the
    // caller decides what to do with it (ADR-0093).
    public async Task<StepOutcome> SendStepAsync(string nodeId, Step step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/steps",
                Purposes.Steps,
                JsonSerializer.SerializeToUtf8Bytes(step, StepJsonContext.Relaxed.Step),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return StepOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return StepOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? StepOutcome.Recorded
                : response.StatusCode switch
                {
                    HttpStatusCode.NotFound => StepOutcome.NoAttempt,
                    HttpStatusCode.RequestEntityTooLarge => StepOutcome.TooLarge,
                    >= HttpStatusCode.InternalServerError => StepOutcome.Unreachable,
                    _ => StepOutcome.Refused,
                };
        }
    }
}
