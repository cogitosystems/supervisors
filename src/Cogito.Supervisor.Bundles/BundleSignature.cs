// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/BundleSignature.cs (feature 0001, ADR-0007).
// The ADRs it names are cogito2's.

using System.Security.Cryptography;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// A bundle's signature (ADR-0282): <c>SHA256SUMS.sig</c>, the DER encoding of an ECDSA P-256 / SHA-256 signature over
/// the exact bytes of <c>SHA256SUMS</c>, which is what <c>openssl dgst -sha256 -sign</c> writes.
/// </summary>
internal static class BundleSignature
{
    public const string FileName = "SHA256SUMS.sig";

    /// <summary>
    /// The id of the first of <paramref name="keys"/> that verifies <paramref name="signature"/> over
    /// <paramref name="sums"/>, or <see langword="null"/> when none does. A signature that is not DER is one no key
    /// verifies.
    /// </summary>
    public static string? VerifyingKey(byte[] sums, byte[] signature, IReadOnlyList<BundleKey> keys)
    {
        foreach (var key in keys)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(key.Pem);

            bool verified;
            try
            {
                verified = ecdsa.VerifyData(sums, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            }
            catch (CryptographicException)
            {
                // a signature that does not parse as DER is not one this key made
                verified = false;
            }

            if (verified)
            {
                return key.Id;
            }
        }

        return null;
    }
}
