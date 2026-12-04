using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

// How the platform took a supervisor's catalogue (ADR-0462).
public enum CatalogueOutcome
{
    // its environments and sizes are recorded
    Reported,

    // the supervisor is refused (403), as at every signed request
    Refused,

    // a machine-bound environment it declared is another supervisor's machine (409 machine-taken): its configuration
    // names another key
    MachineTaken,

    // the environment holds another behaviour for its kind (409 kind, ADR-0012): the variant reports machine_bound
    // otherwise than the supervisor that created it
    WrongKind,

    // the catalogue was invalid (400), or the signature, the clock or the request was refused
    Invalid,

    // the supervisor has not enrolled yet (409), or the platform could not be reached or failed: try again
    Unreachable,
}

public sealed record CatalogueResult(CatalogueOutcome Outcome, string? Detail = null);

public sealed partial class ConnectionClient
{
    // Reports the supervisor's whole catalogue: every environment it deploys into and the sizes it offers in each.
    public async Task<CatalogueResult> ReportCatalogueAsync(string nodeId, CatalogueBody catalogue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/catalogue",
                Purposes.Catalogue,
                JsonSerializer.SerializeToUtf8Bytes(catalogue, ConnectionJsonContext.Default.CatalogueBody),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new CatalogueResult(CatalogueOutcome.Unreachable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return new CatalogueResult(CatalogueOutcome.Unreachable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return new CatalogueResult(CatalogueOutcome.Reported);
            }

            var (type, detail) = await ProblemOfAsync(response, cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.Forbidden => new CatalogueResult(CatalogueOutcome.Refused, detail),
                HttpStatusCode.Conflict when type is MachineTakenProblemType => new CatalogueResult(CatalogueOutcome.MachineTaken, detail),
                HttpStatusCode.Conflict when type is KindProblemType => new CatalogueResult(CatalogueOutcome.WrongKind, detail),
                HttpStatusCode.Conflict or HttpStatusCode.NotFound or >= HttpStatusCode.InternalServerError => new CatalogueResult(CatalogueOutcome.Unreachable, detail),
                _ => new CatalogueResult(CatalogueOutcome.Invalid, detail),
            };
        }
    }

    // a problem's type and what it says: its detail, else the first of its errors
    private static async Task<(string? Type, string? Detail)> ProblemOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = problem.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            var type = root.TryGetProperty("type", out var typed) && typed.ValueKind == JsonValueKind.String ? typed.GetString() : null;
            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
            {
                return (type, detail.GetString());
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var error in errors.EnumerateObject())
                {
                    if (error.Value.ValueKind == JsonValueKind.Array && error.Value.GetArrayLength() > 0)
                    {
                        return (type, $"{error.Name}: {error.Value[0].GetString()}");
                    }
                }
            }

            return (type, null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
