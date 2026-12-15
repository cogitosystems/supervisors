using System.Net;
using System.Net.Http.Json;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// Typed HTTP client over the platform's enrollment/presence endpoints. Its
/// <see cref="HttpClient.BaseAddress"/> is the configured platform base URL, and its
/// paths are built under the <see cref="Connector.Routes"/> supplied at
/// composition (<c>harnesses</c> / <c>supervisors</c>). Serialises with the
/// source-generated <see cref="ConnectionJsonContext"/>.
/// </summary>
public sealed partial class ConnectionClient
{
    /// <summary>The problem type of the <c>409</c> that refuses a node whose environment is of another kind.</summary>
    public const string KindProblemType = "urn:cogito2:supervisor:kind";

    /// <summary>The problem type of the <c>409</c> that refuses a supervisor whose machine-bound environment is another supervisor's machine (ADR-0339).</summary>
    public const string MachineTakenProblemType = "urn:cogito2:supervisor:machine-taken";

    /// <summary>The problem type of the <c>403</c> that refuses a machine whose harness was given a new key (ADR-0260).</summary>
    public const string ReplacedProblemType = "urn:cogito2:harness:replaced";

    private readonly HttpClient http;
    private readonly string segment;
    private readonly Connector connector;

    /// <summary>The program this client connects for, and the host it reports.</summary>
    /// <summary>How this program connects: its routes, its identity key's name, and what its kind reports.</summary>
    public Connector Connector => this.connector;

    public ConnectionClient(HttpClient http, Connector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        this.http = http;
        this.segment = connector.Routes;
        this.connector = connector;
    }

    /// <summary>
    /// Enrolls this node (FR1): POSTs the token, the public key and the provider the connector names, if any, with what
    /// its kind means (ADR-0012), and from <see cref="Connector.Host"/> the program's build digest (ADR-0018), the store
    /// key's source and what protects the store (ADR-0038), and the operating system, architecture and version
    /// (protocol <c>1.10</c>, ADR-0073).
    /// Answers <see cref="EnrollOutcome.Enrolled"/> on a 2xx, <see cref="EnrollOutcome.Refused"/> on a 403 and
    /// <see cref="EnrollOutcome.WrongKind"/> on a 409 that says the node's environment is of another kind, or is a
    /// machine it cannot join (ADR-0339); throws
    /// <see cref="EnrollmentException"/> on any other server rejection (the token or record is bad — terminal).
    /// Transport failures surface as <see cref="HttpRequestException"/>.
    /// </summary>
    public async Task<EnrollOutcome> EnrollAsync(string nodeId, string token, string publicKeySpki, CancellationToken cancellationToken) =>
        (await this.EnrollDetailedAsync(nodeId, token, publicKeySpki, cancellationToken)).Outcome;

    /// <summary>Enrolls this node as <see cref="EnrollAsync"/> does, and says why when the platform refuses it (ADR-0334).</summary>
    public async Task<EnrollAnswer> EnrollDetailedAsync(string nodeId, string token, string publicKeySpki, CancellationToken cancellationToken)
    {
        var host = this.connector.Host;
        var request = this.connector.Provider is { } provider
            ? new EnrollRequest(token, publicKeySpki, provider, this.connector.MachineBound, host.Build, host.KeySource, host.KeyProtection, this.connector.HoldsKeys ? true : null, this.connector.Name, host.Os, host.Architecture, host.Version, host.Deployment)
            : new EnrollRequest(token, publicKeySpki);
        using var response = await this.http.PostAsJsonAsync(
            $"{this.segment}/{nodeId}/enroll", request, ConnectionJsonContext.Default.EnrollRequest, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            return new EnrollAnswer(EnrollOutcome.Enrolled);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            return new EnrollAnswer(EnrollOutcome.Refused, await RefusalOfAsync(response, cancellationToken));
        }

        if (response.StatusCode == HttpStatusCode.Conflict
            && await ProblemAsync(response, cancellationToken) is { Type: KindProblemType or MachineTakenProblemType } problem)
        {
            // the platform's detail says what to do, which the node prints as it stops
            return new EnrollAnswer(EnrollOutcome.WrongKind, Detail: problem.Detail);
        }

        throw new EnrollmentException(
            $"Enrollment for node {nodeId} was rejected with status {(int)response.StatusCode}.");
    }

    /// <summary>
    /// Sends a signed heartbeat (FR1) and classifies the platform's response so the caller
    /// can react — notably enrolling when the platform reports the record is not yet enrolled.
    /// Transport failures are reported as <see cref="HeartbeatOutcome.Unreachable"/>, not thrown.
    /// </summary>
    public async Task<HeartbeatOutcome> HeartbeatAsync(string nodeId, SignedBeat beat, CancellationToken cancellationToken) =>
        (await this.HeartbeatDetailedAsync(nodeId, beat, cancellationToken)).Outcome;

    /// <summary>Sends a signed heartbeat as <see cref="HeartbeatAsync"/> does, and says why when the platform refuses it (ADR-0334).</summary>
    public async Task<HeartbeatAnswer> HeartbeatDetailedAsync(string nodeId, SignedBeat beat, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await this.http.PostAsJsonAsync(
                $"{this.segment}/{nodeId}/heartbeat", beat, ConnectionJsonContext.Default.SignedBeat, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new HeartbeatAnswer(HeartbeatOutcome.Unreachable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return new HeartbeatAnswer(HeartbeatOutcome.Present);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return new HeartbeatAnswer(HeartbeatOutcome.Refused, await RefusalOfAsync(response, cancellationToken));
            }

            return new HeartbeatAnswer(response.StatusCode switch
            {
                HttpStatusCode.Conflict => HeartbeatOutcome.NotEnrolled,
                HttpStatusCode.NotFound => HeartbeatOutcome.NotFound,
                _ => HeartbeatOutcome.Rejected,
            });
        }
    }

    /// <summary>The refusal a <c>403</c> names by its problem type (ADR-0334); one that names none this client knows is <see cref="Refusal.Disabled"/>.</summary>
    internal static async Task<Refusal> RefusalOfAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        Refusals.FromProblemType((await ProblemAsync(response, cancellationToken)).Type);

    /// <summary>Sends a best-effort signed goodbye (FR1) on graceful shutdown. The status is not inspected.</summary>
    public async Task GoodbyeAsync(string nodeId, SignedBeat beat, CancellationToken cancellationToken)
    {
        using var response = await this.http.PostAsJsonAsync(
            $"{this.segment}/{nodeId}/goodbye", beat, ConnectionJsonContext.Default.SignedBeat, cancellationToken);
    }
}
