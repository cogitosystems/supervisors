// Adapted from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/tests/Cogito2.Gateway.Setup.Tests/TestBundleKeys.cs (feature 0001, ADR-0007).

using System.Security.Cryptography;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>
/// Bundle keys made for this run (cogito2 ADR-0282): <see cref="Trusted"/> signs the tests' bundles and is the one key
/// the tests' <see cref="SignatureVerifier"/> holds, as <c>bundle-1</c> is the released one; <see cref="Rotated"/> is a
/// second key a rotation adds; <see cref="Stranger"/> is a key nothing holds.
/// </summary>
internal static class TestBundleKeys
{
    public static ECDsa Trusted { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static ECDsa Rotated { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static ECDsa Stranger { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>What the tests' verifier trusts: <see cref="Trusted"/> alone, as <c>test-1</c>.</summary>
    public static IReadOnlyList<BundleKey> All { get; } = [Key("test-1", Trusted)];

    /// <summary>The verifier the tests use, trusting <see cref="All"/>.</summary>
    public static SignatureVerifier Verifier { get; } = new(All);

    public static BundleKey Key(string id, ECDsa key) => new(id, key.ExportSubjectPublicKeyInfoPem());

    /// <summary>A signature over <paramref name="sums"/>, as the build and <c>openssl dgst -sha256 -sign</c> write it.</summary>
    public static byte[] Sign(byte[] sums, ECDsa key) =>
        key.SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
}
