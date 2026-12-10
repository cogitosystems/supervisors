using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>How the platform took a supervisor's report on an assignment (ADR-0295).</summary>
public enum ReportOutcome
{
    /// <summary>It was recorded, and the assignment renewed or ended.</summary>
    Taken,

    /// <summary>The assignment is no longer this supervisor's at that epoch (409): stop acting on the harness.</summary>
    Lost,

    /// <summary>No such harness (404): it is gone.</summary>
    NotFound,

    /// <summary>The supervisor is disabled (403).</summary>
    Disabled,

    /// <summary>The signature, the clock or the body was refused.</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>How the platform answered a request for an assigned harness's connection key (ADR-0298).</summary>
public enum ConnectionKeyOutcome
{
    /// <summary>The key was released and opened.</summary>
    Released,

    /// <summary>The assignment is no longer this supervisor's at that epoch (409).</summary>
    Lost,

    /// <summary>No such harness (404).</summary>
    NotFound,

    /// <summary>The supervisor is disabled (403).</summary>
    Disabled,

    /// <summary>The signature, the clock or the body was refused, or the answer did not open.</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>A connection key's release: the key, which the caller writes nowhere but the gateway's standard input, and the tenant the platform named.</summary>
public sealed record ConnectionKeyRelease(ConnectionKeyOutcome Outcome, string? Key = null, string? Tenant = null);

/// <summary>
/// A supervisor's work (ADR-0300): its assignments, its reports, and the connection key of a harness it is to deploy.
/// Each is a request signed for its own purpose by <see cref="SignedRequestHandler"/>; the supervisor's event stream is
/// <see cref="OpenEventsAsync"/>, which carries <c>work</c>.
/// </summary>
public sealed partial class ConnectionClient
{
    /// <summary>The problem type of the <c>409</c> that says an assignment is lost.</summary>
    public const string AssignmentLostProblemType = "urn:cogito2:supervisor:assignment-lost";

    /// <summary>
    /// The supervisor's live assignments and machine work, each list empty when the platform sent none (a platform before
    /// protocol <c>1.6</c> sends no <c>machines</c>), and the machines it holds, <see langword="null"/> when the platform sent no
    /// <c>held</c> (one before protocol <c>1.12</c>, ADR-0076); or <see langword="null"/> when the platform would not say.
    /// </summary>
    public async Task<WorkAssignments?> GetWorkAsync(string nodeId, CancellationToken cancellationToken)
    {
        using var response = await this.SendSignedAsync(
            HttpMethod.Get, $"{this.segment}/{nodeId}/work", Purposes.Work, null, HttpCompletionOption.ResponseContentRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        try
        {
            var work = await response.Content.ReadFromJsonAsync(ConnectionJsonContext.Default.WorkAssignments, cancellationToken);
            return new WorkAssignments(work?.Assignments ?? [], work?.Machines ?? [], work?.Held);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reports on an assignment (ADR-0295): its phase, and its end when <see cref="WorkReport.Outcome"/> says so.</summary>
    public async Task<ReportOutcome> ReportWorkAsync(string nodeId, string harness, WorkReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/work/{harness}/report",
                Purposes.WorkReport,
                JsonSerializer.SerializeToUtf8Bytes(report, ConnectionJsonContext.Default.WorkReport),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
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

    /// <summary>
    /// Asks for an assigned harness's connection key (ADR-0298): makes a P-256 key for this request alone, sends its
    /// public half with the assignment's epoch, and opens the answer with the private half, which is then discarded.
    /// Issuing it retires the identity the harness had, so a supervisor asks only for a machine with none to keep.
    /// </summary>
    public async Task<ConnectionKeyRelease> ReleaseConnectionKeyAsync(string nodeId, string harness, int epoch, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(harness, "N", out var harnessId) && !Guid.TryParse(harness, out harnessId))
        {
            return new ConnectionKeyRelease(ConnectionKeyOutcome.NotFound);
        }

        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ask = new ConnectionKeyRequest(epoch, Base64Url.EncodeToString(Hpke.PointOf(ephemeral)));

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/work/{harness}/key",
                Purposes.ConnectionKey,
                JsonSerializer.SerializeToUtf8Bytes(ask, ConnectionJsonContext.Default.ConnectionKeyRequest),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new ConnectionKeyRelease(ConnectionKeyOutcome.Unreachable);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return new ConnectionKeyRelease(response.StatusCode switch
                {
                    HttpStatusCode.Conflict => ConnectionKeyOutcome.Lost,
                    HttpStatusCode.NotFound => ConnectionKeyOutcome.NotFound,
                    HttpStatusCode.Forbidden => ConnectionKeyOutcome.Disabled,
                    >= HttpStatusCode.InternalServerError => ConnectionKeyOutcome.Unreachable,
                    _ => ConnectionKeyOutcome.Rejected,
                });
            }

            try
            {
                var released = await response.Content.ReadFromJsonAsync(ConnectionJsonContext.Default.ReleaseResponse, cancellationToken);
                if (released is not { SealedKey: { Length: > 0 } sealedKey, Tenant: { Length: > 0 } tenant })
                {
                    return new ConnectionKeyRelease(ConnectionKeyOutcome.Rejected);
                }

                var key = Hpke.Open(ephemeral, SealingInfo.ConnectionKey(tenant, harnessId), [], Base64Url.DecodeFromChars(sealedKey));
                try
                {
                    return new ConnectionKeyRelease(ConnectionKeyOutcome.Released, Encoding.UTF8.GetString(key), tenant);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
            catch (Exception exception) when (exception is JsonException or FormatException or CryptographicException)
            {
                // an answer that does not open is not the platform's
                return new ConnectionKeyRelease(ConnectionKeyOutcome.Rejected);
            }
        }
    }
}
