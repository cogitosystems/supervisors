using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>How the platform took a supervisor's preflight report (ADR-0329).</summary>
public enum PreflightReportOutcome
{
    /// <summary>It was recorded as the supervisor's latest.</summary>
    Taken,

    /// <summary>The supervisor has not enrolled yet (409): it may report once it has.</summary>
    NotEnrolled,

    /// <summary>The supervisor is disabled (403).</summary>
    Disabled,

    /// <summary>No such supervisor (404).</summary>
    NotFound,

    /// <summary>The signature, the clock or the report was refused.</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>A supervisor's preflight report (ADR-0329), a request signed for <see cref="Purposes.Preflight"/>.</summary>
public sealed partial class ConnectionClient
{
    /// <summary>Reports the supervisor's preflight: every check it ran, which the platform keeps as its latest.</summary>
    public async Task<PreflightReportOutcome> ReportPreflightAsync(string nodeId, IReadOnlyList<PreflightCheckBody> checks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checks);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/preflight",
                Purposes.Preflight,
                JsonSerializer.SerializeToUtf8Bytes(new PreflightReport(checks), ConnectionJsonContext.Default.PreflightReport),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return PreflightReportOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return PreflightReportOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? PreflightReportOutcome.Taken
                : response.StatusCode switch
                {
                    HttpStatusCode.Conflict => PreflightReportOutcome.NotEnrolled,
                    HttpStatusCode.NotFound => PreflightReportOutcome.NotFound,
                    HttpStatusCode.Forbidden => PreflightReportOutcome.Disabled,
                    >= HttpStatusCode.InternalServerError => PreflightReportOutcome.Unreachable,
                    _ => PreflightReportOutcome.Rejected,
                };
        }
    }
}
