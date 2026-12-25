using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Sealing;

/// <summary>
/// A node's signed request (ADR-0270): every route a node calls beyond enrol, heartbeat and goodbye carries two
/// headers, the time in Unix seconds and an ECDSA P-256 / SHA-256 signature, base64url, over the canonical string
/// <c>{purpose}\n{id:N}\n{timestamp}\n{base64url(SHA-256(body))}</c>. The purpose line means a captured request or beat
/// cannot be replayed as another kind, and the body's hash that a signature cannot be reused with another body. The
/// platform verifies it in <c>BeatVerifier.VerifyRequest</c>, the one place the rule is written.
/// </summary>
public static class SignedRequest
{
    /// <summary>The header carrying when the request was signed, in Unix seconds.</summary>
    public const string TimestampHeader = "X-Cogito-Timestamp";

    /// <summary>The header carrying the signature, base64url.</summary>
    public const string SignatureHeader = "X-Cogito-Signature";

    /// <summary>The signature's format, as a beat's: raw r ‖ s.</summary>
    public const DSASignatureFormat SignatureFormat = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    /// <summary>The bytes that are signed. An empty body is hashed as empty.</summary>
    public static byte[] Canonical(string purpose, Guid id, long timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(body, hash);
        return Canonical(purpose, id, timestamp, Base64Url.EncodeToString(hash));
    }

    /// <summary>The bytes that are signed, from the body's hash as base64url.</summary>
    public static byte[] Canonical(string purpose, Guid id, long timestamp, string bodyHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        ArgumentException.ThrowIfNullOrEmpty(bodyHash);

        return Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{purpose}\n{id:N}\n{timestamp}\n{bodyHash}"));
    }

    /// <summary>The base64url SHA-256 of a body, as the canonical string holds it.</summary>
    public static string HashOf(ReadOnlySpan<byte> body)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(body, hash);
        return Base64Url.EncodeToString(hash);
    }

    /// <summary>The signature of a request, base64url, for <see cref="SignatureHeader"/>.</summary>
    public static string Sign(ECDsa key, string purpose, Guid id, long timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(key);

        var signature = key.SignData(Canonical(purpose, id, timestamp, body), HashAlgorithmName.SHA256, SignatureFormat);
        return Base64Url.EncodeToString(signature);
    }
}

/// <summary>The purposes a node signs a request for (ADR-0270, ADR-0274): one per route, so that none stands in for another.</summary>
public static class Purposes
{
    /// <summary>Being released the store key: <c>POST /{harnesses|supervisors}/{id}/storekey</c>.</summary>
    public const string StoreKey = "cogito2-store-key";

    /// <summary>Holding the gateway's event stream: <c>GET /harnesses/{id}/events</c>.</summary>
    public const string Events = "cogito2-events";

    /// <summary>Reporting the sealing key and the names held: <c>POST /harnesses/{id}/secrets/report</c>.</summary>
    public const string SecretsReport = "cogito2-secrets-report";

    /// <summary>Taking the waiting operations: <c>POST /harnesses/{id}/secrets</c>.</summary>
    public const string Secrets = "cogito2-secrets";

    /// <summary>Acknowledging what was done: <c>POST /harnesses/{id}/secrets/ack</c>.</summary>
    public const string SecretsAck = "cogito2-secrets-ack";

    /// <summary>Reading the supervisor's live assignments: <c>GET /supervisors/{id}/work</c> (ADR-0300).</summary>
    public const string Work = "cogito2-work";

    /// <summary>Reporting on an assignment: <c>POST /supervisors/{id}/work/{harness}/report</c> (ADR-0295).</summary>
    public const string WorkReport = "cogito2-work-report";

    /// <summary>Being released an assigned harness's connection key: <c>POST /supervisors/{id}/work/{harness}/key</c> (ADR-0298).</summary>
    public const string ConnectionKey = "cogito2-connection-key";

    /// <summary>Fetching the harness's configuration: <c>GET /harnesses/{id}/configuration</c> (ADR-0309, ADR-0310).</summary>
    public const string Configuration = "cogito2-configuration";

    /// <summary>Reporting a configuration applied or rejected: <c>POST /harnesses/{id}/configuration/report</c> (ADR-0310, ADR-0311).</summary>
    public const string ConfigurationReport = "cogito2-configuration-report";

    /// <summary>Reporting a supervisor's preflight: <c>POST /supervisors/{id}/preflight</c> (ADR-0329).</summary>
    public const string Preflight = "cogito2-preflight";

    // Reporting a supervisor's catalogue, the environments and sizes it deploys into: POST /supervisors/{id}/catalogue (ADR-0462).
    public const string Catalogue = "cogito2-catalogue";

    // Reporting one of a supervisor's machines, as Setup's machine-status says it is: POST /supervisors/{id}/machines/report
    // (feature 0029, ADR-0043).
    public const string MachineReport = "cogito2-machine-report";

    // Reporting a supervisor's machine work: POST /supervisors/{id}/machines/work/report (feature 0029, ADR-0044).
    public const string MachineWorkReport = "cogito2-machine-work-report";

    // Sending a step of an attempt: POST /supervisors/{id}/steps (protocol 1.14, feature 0087, ADR-0093).
    public const string Steps = "cogito2-steps";

    // Taking the logs asked of a supervisor: POST /supervisors/{id}/logs/take (protocol 1.15, feature 0088, ADR-0098).
    public const string LogsTake = "cogito2-logs-take";

    // Answering an ask for logs: POST /supervisors/{id}/logs (protocol 1.15, feature 0088, ADR-0098).
    public const string Logs = "cogito2-logs";
}

/// <summary>What a sealed value is bound to, its HPKE <c>info</c>, so that it opens for nothing else (ADR-0270, ADR-0273).</summary>
public static class SealingInfo
{
    /// <summary>A released store key's: <c>cogito2-store-key|{tenant}|{id:N}</c>.</summary>
    public static byte[] StoreKey(string tenant, Guid id)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenant);
        return Encoding.UTF8.GetBytes($"cogito2-store-key|{tenant}|{id:N}");
    }

    /// <summary>A harness's connection key released to the supervisor assigned it: <c>cogito2-connection-key|{tenant}|{harness id:N}</c> (ADR-0298).</summary>
    public static byte[] ConnectionKey(string tenant, Guid harness)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenant);
        return Encoding.UTF8.GetBytes($"cogito2-connection-key|{tenant}|{harness:N}");
    }

    /// <summary>A secret's: <c>cogito2-secret|{tenant}|{harness id:N}|{name}|{version}</c>.</summary>
    public static byte[] Secret(string tenant, Guid harness, string name, int version)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenant);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"cogito2-secret|{tenant}|{harness:N}|{name}|{version}"));
    }
}
