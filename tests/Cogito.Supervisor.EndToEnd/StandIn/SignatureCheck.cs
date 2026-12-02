using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;
using Microsoft.AspNetCore.Http;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// The signatures of <c>protocol/signing.md</c>, checked as the platform checks them: a beat's in its body, a signed
/// request's in its headers for its route's purpose, each by the identity key the node enrolled, within five minutes of
/// the stand-in's clock. Each answers why it fails, or none.
/// </summary>
internal static class SignatureCheck
{
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(5);

    /// <summary>Why a beat (<c>heartbeat</c>, <c>goodbye</c>) of <paramref name="node"/> does not verify, or none.</summary>
    public static string? Beat(StandInNode node, ReadOnlySpan<byte> body)
    {
        using var beat = JsonDocument.Parse(body.ToArray());
        if (!beat.RootElement.TryGetProperty("timestamp_utc", out var stamp)
            || !DateTimeOffset.TryParse(stamp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp)
            || !beat.RootElement.TryGetProperty("signature", out var signed))
        {
            return "it has no timestamp_utc or signature";
        }

        if ((DateTimeOffset.UtcNow - timestamp).Duration() > Skew)
        {
            return $"its timestamp {timestamp:O} is more than five minutes from the stand-in's clock";
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signed.GetString()!);
        }
        catch (FormatException)
        {
            return "its signature is not standard base64";
        }

        var assertion = Encoding.UTF8.GetBytes(
            $"{node.Id}\n{timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture)}");
        return Verifies(node, assertion, signature) ? null : "its signature does not verify with the enrolled key";
    }

    /// <summary>Why a signed request of <paramref name="node"/> for <paramref name="purpose"/> does not verify, or none.</summary>
    public static string? Request(StandInNode node, string purpose, HttpRequest request, ReadOnlySpan<byte> body)
    {
        if (request.Headers[SignedRequest.TimestampHeader].SingleOrDefault() is not { } stamp
            || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp)
            || request.Headers[SignedRequest.SignatureHeader].SingleOrDefault() is not { } signed)
        {
            return $"it has no {SignedRequest.TimestampHeader} or {SignedRequest.SignatureHeader}";
        }

        if ((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(timestamp)).Duration() > Skew)
        {
            return $"its timestamp {timestamp} is more than five minutes from the stand-in's clock";
        }

        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(signed);
        }
        catch (FormatException)
        {
            return "its signature is not base64url";
        }

        var canonical = SignedRequest.Canonical(purpose, Guid.ParseExact(node.Id, "N"), timestamp, body);
        return Verifies(node, canonical, signature) ? null : $"its signature does not verify for {purpose} with the enrolled key";
    }

    private static bool Verifies(StandInNode node, byte[] data, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(node.Enrolled!), out _);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
