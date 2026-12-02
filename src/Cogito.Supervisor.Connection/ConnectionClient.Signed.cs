using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>How the platform answered a request for the store key (ADR-0270).</summary>
public enum ReleaseOutcome
{
    /// <summary>The key was released and opened.</summary>
    Released,

    /// <summary>The node has not enrolled the identity it signed with (409): enrol, then ask again.</summary>
    NotEnrolled,

    /// <summary>The platform refuses the node (403), for the <see cref="StoreKeyRelease.Refusal"/> its answer names (ADR-0334).</summary>
    Refused,

    /// <summary>The platform holds no key for this node (409 with a key-not-held problem): its environment keeps its keys elsewhere.</summary>
    KeyNotHeld,

    /// <summary>No node of that id (404).</summary>
    NotFound,

    /// <summary>The signature or the clock was refused (401, 400), or the answer was not one that opens.</summary>
    Rejected,

    /// <summary>The platform could not be reached, or failed.</summary>
    Unreachable,
}

/// <summary>A release's answer: the key when it was released, which the caller zeroes, the tenant the platform named, and why it was refused.</summary>
public sealed record StoreKeyRelease(ReleaseOutcome Outcome, byte[]? Key = null, string? Tenant = null, string? Detail = null, Refusal? Refusal = null);

/// <summary>What waits for a gateway: the tenant each sealed value's <c>info</c> names, and the operations.</summary>
public sealed record WaitingSecrets(string Tenant, IReadOnlyList<SecretOperation> Operations);

/// <summary>
/// The requests a node signs (ADR-0270), each for a purpose of its own. They are signed by
/// <see cref="SignedRequestHandler"/>, which the client's <see cref="HttpClient"/> must carry.
/// </summary>
public sealed partial class ConnectionClient
{
    /// <summary>The suffix of the problem type of the <c>409</c> that says the platform holds no key for the node.</summary>
    public const string KeyNotHeldProblemSuffix = ":key-not-held";

    /// <summary>
    /// Asks for the node's store key (ADR-0270): makes a P-256 key for this request alone, sends its public half in a
    /// request signed for <see cref="Purposes.StoreKey"/>, and opens the answer with the private half, which is then
    /// discarded. Nothing between the platform and this process sees the key.
    /// </summary>
    public async Task<StoreKeyRelease> ReleaseStoreKeyAsync(string nodeId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(nodeId, "N", out var id) && !Guid.TryParse(nodeId, out id))
        {
            return new StoreKeyRelease(ReleaseOutcome.NotFound);
        }

        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ask = new ReleaseRequest(Base64Url.EncodeToString(Hpke.PointOf(ephemeral)));

        HttpResponseMessage response;
        try
        {
            response = await this.SendSignedAsync(
                HttpMethod.Post,
                $"{this.segment}/{nodeId}/storekey",
                Purposes.StoreKey,
                JsonSerializer.SerializeToUtf8Bytes(ask, ConnectionJsonContext.Default.ReleaseRequest),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new StoreKeyRelease(ReleaseOutcome.Unreachable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return await OpenAsync(response, ephemeral, id, cancellationToken);
            }

            var problem = await ProblemAsync(response, cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.Forbidden => new StoreKeyRelease(ReleaseOutcome.Refused, Refusal: Refusals.FromProblemType(problem.Type)),
                HttpStatusCode.Conflict when problem.Type?.EndsWith(KeyNotHeldProblemSuffix, StringComparison.Ordinal) == true =>
                    new StoreKeyRelease(ReleaseOutcome.KeyNotHeld, Detail: problem.Detail),
                HttpStatusCode.Conflict => new StoreKeyRelease(ReleaseOutcome.NotEnrolled),
                HttpStatusCode.NotFound => new StoreKeyRelease(ReleaseOutcome.NotFound),
                >= HttpStatusCode.InternalServerError => new StoreKeyRelease(ReleaseOutcome.Unreachable),
                _ => new StoreKeyRelease(ReleaseOutcome.Rejected),
            };
        }
    }

    /// <summary>
    /// Reports the gateway's sealing key, base64url SubjectPublicKeyInfo, and the names and versions its store holds,
    /// before it opens its stream (ADR-0273). Answers whether the platform took it.
    /// </summary>
    public async Task<bool> ReportSecretsAsync(string nodeId, string sealingKey, IReadOnlyList<SecretVersion> secrets, CancellationToken cancellationToken)
    {
        using var response = await this.SendSignedAsync(
            HttpMethod.Post,
            $"{this.segment}/{nodeId}/secrets/report",
            Purposes.SecretsReport,
            JsonSerializer.SerializeToUtf8Bytes(new SecretsReport(sealingKey, secrets), ConnectionJsonContext.Default.SecretsReport),
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Opens the gateway's event stream (ADR-0274) and answers the response as soon as its headers are in: the caller
    /// reads Server-Sent Events from its content until it ends, and disposes it.
    /// </summary>
    public Task<HttpResponseMessage> OpenEventsAsync(string nodeId, CancellationToken cancellationToken) =>
        this.SendSignedAsync(HttpMethod.Get, $"{this.segment}/{nodeId}/events", Purposes.Events, null, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    /// <summary>The sets and removals waiting for this gateway, or <see langword="null"/> when the platform would not say.</summary>
    public async Task<WaitingSecrets?> TakeSecretsAsync(string nodeId, CancellationToken cancellationToken)
    {
        using var response = await this.SendSignedAsync(
            HttpMethod.Post, $"{this.segment}/{nodeId}/secrets", Purposes.Secrets, null, HttpCompletionOption.ResponseContentRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        try
        {
            var waiting = await response.Content.ReadFromJsonAsync(ConnectionJsonContext.Default.SecretOperations, cancellationToken);
            return waiting is { Tenant: { Length: > 0 } tenant } ? new WaitingSecrets(tenant, waiting.Operations ?? []) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Tells the platform what the gateway did, so that the requests waiting on it answer.</summary>
    public async Task<bool> AcknowledgeSecretsAsync(string nodeId, IReadOnlyList<SecretVersion> done, CancellationToken cancellationToken)
    {
        using var response = await this.SendSignedAsync(
            HttpMethod.Post,
            $"{this.segment}/{nodeId}/secrets/ack",
            Purposes.SecretsAck,
            JsonSerializer.SerializeToUtf8Bytes(new SecretsAcknowledgement(done), ConnectionJsonContext.Default.SecretsAcknowledgement),
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        return response.IsSuccessStatusCode;
    }

    private static async Task<StoreKeyRelease> OpenAsync(HttpResponseMessage response, ECDiffieHellman ephemeral, Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var released = await response.Content.ReadFromJsonAsync(ConnectionJsonContext.Default.ReleaseResponse, cancellationToken);
            if (released is not { SealedKey: { Length: > 0 } sealedKey, Tenant: { Length: > 0 } tenant })
            {
                return new StoreKeyRelease(ReleaseOutcome.Rejected);
            }

            var key = Hpke.Open(ephemeral, SealingInfo.StoreKey(tenant, id), [], Base64Url.DecodeFromChars(sealedKey));
            return new StoreKeyRelease(ReleaseOutcome.Released, key, tenant);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or CryptographicException)
        {
            // an answer that does not open is not the platform's
            return new StoreKeyRelease(ReleaseOutcome.Rejected);
        }
    }

    private async Task<HttpResponseMessage> SendSignedAsync(
        HttpMethod method,
        string path,
        string purpose,
        byte[]? body,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Options.Set(SignedRequestHandler.Purpose, purpose);

        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        return await this.http.SendAsync(request, completion, cancellationToken);
    }

    /// <summary>The type and detail of the problem (RFC 7807) a response carries, if it carries one.</summary>
    private static async Task<(string? Type, string? Detail)> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json"))
        {
            return (null, null);
        }

        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var problem = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);

            return problem.RootElement.ValueKind == JsonValueKind.Object
                ? (Text(problem.RootElement, "type"), Text(problem.RootElement, "detail"))
                : (null, null);
        }
        catch (JsonException)
        {
            return (null, null);
        }

        static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
