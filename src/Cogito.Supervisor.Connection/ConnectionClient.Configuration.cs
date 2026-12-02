using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>How the platform took a gateway's report on a configuration (ADR-0310).</summary>
public enum ConfigurationReportOutcome
{
    /// <summary>It was recorded.</summary>
    Recorded,

    /// <summary>The version is no longer the current one (409): nothing was recorded, and the gateway fetches again on its next hint.</summary>
    Stale,

    /// <summary>The harness is disabled, or was given a new key (403).</summary>
    Disabled,

    /// <summary>No such harness (404).</summary>
    NotFound,

    /// <summary>The signature, the clock or the body was refused.</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>
/// A harness's configuration as the platform composed it (ADR-0309): the gateway's desired state without
/// <c>runtime</c>, and its version, the fingerprint of the document (ADR-0310).
/// </summary>
public sealed record FetchedConfiguration(string Version, JsonObject Document);

/// <summary>A harness's configuration (ADR-0309 to ADR-0311): fetched, and reported applied or rejected.</summary>
public sealed partial class ConnectionClient
{
    /// <summary>The problem type of the <c>409</c> that says a report names a version that is no longer current.</summary>
    public const string ConfigurationChangedProblemType = "urn:cogito2:harness:configuration-changed";

    /// <summary>
    /// The harness's current configuration, or <see langword="null"/> when the platform would not say: unreachable,
    /// refusing, or answering what is not a configuration.
    /// </summary>
    public async Task<FetchedConfiguration?> GetConfigurationAsync(string nodeId, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Get, $"{this.segment}/{nodeId}/configuration", Purposes.Configuration, null, HttpCompletionOption.ResponseContentRead, cancellationToken);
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
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            try
            {
                var configuration = await response.Content.ReadFromJsonAsync(ConnectionJsonContext.Default.ConfigurationResponse, cancellationToken);
                return configuration is { Version: { Length: > 0 } version, Document: { } document }
                    ? new FetchedConfiguration(version, document)
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Reports the configuration of <paramref name="version"/> applied, with its <paramref name="warnings"/>, or, when
    /// <paramref name="errors"/> is given, rejected with them (ADR-0311).
    /// </summary>
    public async Task<ConfigurationReportOutcome> ReportConfigurationAsync(
        string nodeId,
        string version,
        IReadOnlyList<string>? warnings,
        IReadOnlyList<string>? errors,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);

        var report = errors is null
            ? new ConfigurationReport(version, true, warnings ?? [], null)
            : new ConfigurationReport(version, null, null, errors);

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/configuration/report",
                Purposes.ConfigurationReport,
                JsonSerializer.SerializeToUtf8Bytes(report, ConnectionJsonContext.Default.ConfigurationReport),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return ConfigurationReportOutcome.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the client timed out
            return ConfigurationReportOutcome.Unreachable;
        }

        using (response)
        {
            return response.IsSuccessStatusCode
                ? ConfigurationReportOutcome.Recorded
                : response.StatusCode switch
                {
                    HttpStatusCode.Conflict => ConfigurationReportOutcome.Stale,
                    HttpStatusCode.Forbidden => ConfigurationReportOutcome.Disabled,
                    HttpStatusCode.NotFound => ConfigurationReportOutcome.NotFound,
                    >= HttpStatusCode.InternalServerError => ConfigurationReportOutcome.Unreachable,
                    _ => ConfigurationReportOutcome.Rejected,
                };
        }
    }
}
