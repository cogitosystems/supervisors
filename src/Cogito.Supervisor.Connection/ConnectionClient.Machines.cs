using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>How the platform took a supervisor's report of one of its machines (feature 0029, ADR-0043).</summary>
public enum MachineReportOutcome
{
    /// <summary>It was recorded as the machine's latest (204).</summary>
    Taken,

    /// <summary>
    /// The platform knows no such machine of the supervisor's, or doesn't know the route (404): a platform before protocol
    /// <c>1.5</c>. It is reported again at the machine's next read.
    /// </summary>
    NotFound,

    /// <summary>The supervisor has not enrolled yet (409): it may report once it has.</summary>
    NotEnrolled,

    /// <summary>The supervisor is refused (403).</summary>
    Disabled,

    /// <summary>The report, the signature or the clock was refused (400, 401).</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>
/// A supervisor's machines (feature 0029): the report of each, a request signed for <see cref="Purposes.MachineReport"/>,
/// and the report on a piece of machine work, signed for <see cref="Purposes.MachineWorkReport"/>.
/// </summary>
public sealed partial class ConnectionClient
{
    /// <summary>Reports one of the supervisor's machines as Setup's <c>machine-status</c> says it is (ADR-0043).</summary>
    public async Task<MachineReportOutcome> ReportMachineAsync(string nodeId, MachineReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/machines/report",
                Purposes.MachineReport,
                JsonSerializer.SerializeToUtf8Bytes(report, ConnectionJsonContext.Default.MachineReport),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return MachineReportOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return MachineReportOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? MachineReportOutcome.Taken
                : response.StatusCode switch
                {
                    HttpStatusCode.NotFound => MachineReportOutcome.NotFound,
                    HttpStatusCode.Conflict => MachineReportOutcome.NotEnrolled,
                    HttpStatusCode.Forbidden => MachineReportOutcome.Disabled,
                    >= HttpStatusCode.InternalServerError => MachineReportOutcome.Unreachable,
                    _ => MachineReportOutcome.Rejected,
                };
        }
    }

    /// <summary>
    /// Reports on a piece of machine work (ADR-0044): its phase, and its end when <see cref="MachineWorkReport.Outcome"/>
    /// says so; answered as a harness's report is (<see cref="ReportWorkAsync"/>).
    /// </summary>
    public async Task<ReportOutcome> ReportMachineWorkAsync(string nodeId, MachineWorkReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/machines/work/report",
                Purposes.MachineWorkReport,
                JsonSerializer.SerializeToUtf8Bytes(report, ConnectionJsonContext.Default.MachineWorkReport),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return ReportOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return ReportOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? ReportOutcome.Taken
                : response.StatusCode switch
                {
                    HttpStatusCode.Conflict => ReportOutcome.Lost,
                    HttpStatusCode.NotFound => ReportOutcome.NotFound,
                    HttpStatusCode.Forbidden => ReportOutcome.Disabled,
                    >= HttpStatusCode.InternalServerError => ReportOutcome.Unreachable,
                    _ => ReportOutcome.Rejected,
                };
        }
    }
}
