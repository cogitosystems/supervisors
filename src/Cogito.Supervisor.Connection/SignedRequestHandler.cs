using System.Globalization;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// Signs each request that names a purpose (ADR-0270): it hashes the body as it will be sent, signs the canonical
/// string of <see cref="SignedRequest"/> with the node's identity key, and sets the two headers. A request that names
/// no purpose, as enrol, heartbeat and goodbye do not, passes through untouched: a beat is signed in its body, by the
/// rule it has always had.
/// </summary>
public sealed class SignedRequestHandler : DelegatingHandler
{
    /// <summary>The purpose a request is signed for, one of <see cref="Purposes"/>; set on the request's options.</summary>
    public static readonly HttpRequestOptionsKey<string> Purpose = new("cogito2-purpose");

    private readonly Func<IdentityKey> identity;
    private readonly Func<string> nodeId;
    private readonly TimeProvider time;

    /// <param name="identity">The node's identity key, asked for at each signed request.</param>
    /// <param name="nodeId">The node's id, the 32 hex digits of its GUID, asked for at each signed request.</param>
    public SignedRequestHandler(Func<IdentityKey> identity, Func<string> nodeId, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(nodeId);
        ArgumentNullException.ThrowIfNull(time);

        this.identity = identity;
        this.nodeId = nodeId;
        this.time = time;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Options.TryGetValue(Purpose, out var purpose))
        {
            var id = this.nodeId();
            if (!Guid.TryParseExact(id, "N", out var node) && !Guid.TryParse(id, out node))
            {
                throw new InvalidOperationException($"The node id '{id}' is not an id a request can be signed for.");
            }

            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var timestamp = this.time.GetUtcNow().ToUnixTimeSeconds();

            request.Headers.Remove(SignedRequest.TimestampHeader);
            request.Headers.Remove(SignedRequest.SignatureHeader);
            request.Headers.Add(SignedRequest.TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add(SignedRequest.SignatureHeader, this.identity().SignRequest(purpose, node, timestamp, body));
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
