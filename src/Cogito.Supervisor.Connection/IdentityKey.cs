using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// A node's durable identity (ADR-0004): a self-generated ECDSA P-256 keypair. Exposes the public SPKI
/// for enrollment and signs heartbeat assertions. It deals only in key material as strings — generating a
/// keypair, importing one, and exporting the private half — and knows nothing about where that material is
/// kept. Persisting the private key is the host's concern; it owns the secret store and wires it in.
/// </summary>
/// <remarks>
/// Holding key material means the node has identity — <b>not</b> that the platform has it enrolled.
/// Enrollment is a platform-side fact the node learns from heartbeat responses (see
/// <see cref="HeartbeatService"/>), never inferred here.
/// </remarks>
public sealed class IdentityKey : IDisposable
{
    // Must match Cogito2.Api.Enrollment.BeatVerifier.SignatureFormat exactly.
    private const DSASignatureFormat SignatureFormat = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    private readonly ECDsa ecdsa;

    private IdentityKey(ECDsa ecdsa)
    {
        this.ecdsa = ecdsa;
    }

    /// <summary>Base64 SubjectPublicKeyInfo of the public key, sent at enrollment.</summary>
    public string PublicKeySpki => Convert.ToBase64String(this.ecdsa.ExportSubjectPublicKeyInfo());

    /// <summary>Generates a fresh P-256 keypair.</summary>
    public static IdentityKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>Rehydrates an identity from a base64 PKCS#8 private key (as returned by <see cref="ExportPrivateKey"/>).</summary>
    public static IdentityKey FromPrivateKey(string privateKeyPkcs8Base64)
    {
        ArgumentException.ThrowIfNullOrEmpty(privateKeyPkcs8Base64);
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyPkcs8Base64), out _);
        return new IdentityKey(ecdsa);
    }

    /// <summary>
    /// Loads the private key returned by <paramref name="load"/> if present, otherwise generates a fresh
    /// keypair and hands its private half to <paramref name="save"/> to persist. A convenience over the
    /// host's secret store expressed purely as string delegates, so the "generate once, reuse thereafter"
    /// invariant lives in one place without the client depending on any store abstraction.
    /// </summary>
    public static IdentityKey LoadOrCreate(Func<string?> load, Action<string> save)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(save);

        var existing = load();
        if (existing is not null)
        {
            return FromPrivateKey(existing);
        }

        var created = Create();
        save(created.ExportPrivateKey());
        return created;
    }

    /// <summary>The base64 PKCS#8 private key, for the host to persist in its secret store.</summary>
    public string ExportPrivateKey() => Convert.ToBase64String(this.ecdsa.ExportPkcs8PrivateKey());

    /// <summary>
    /// Signs the canonical heartbeat assertion <c>nodeId "\n" timestamp</c> (timestamp
    /// as full-precision UTC ISO 8601) and returns the base64 raw ECDSA signature. The
    /// platform reproduces the same bytes to verify (ADR-0004).
    /// </summary>
    public string Sign(string nodeId, DateTimeOffset timestampUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(nodeId);
        var assertion = Encoding.UTF8.GetBytes($"{nodeId}\n{timestampUtc.UtcDateTime:O}");
        var signature = this.ecdsa.SignData(assertion, HashAlgorithmName.SHA256, SignatureFormat);
        return Convert.ToBase64String(signature);
    }

    /// <summary>
    /// Signs a request for <paramref name="purpose"/> (ADR-0270): the canonical string of
    /// <see cref="Cogito.Supervisor.Sealing.SignedRequest"/> over the purpose, the node's id, the time in Unix seconds and
    /// the body's hash, as base64url. A beat's signature is over other bytes, so neither stands in for the other.
    /// </summary>
    public string SignRequest(string purpose, Guid nodeId, long timestamp, ReadOnlySpan<byte> body) =>
        Cogito.Supervisor.Sealing.SignedRequest.Sign(this.ecdsa, purpose, nodeId, timestamp, body);

    public void Dispose() => this.ecdsa.Dispose();
}
