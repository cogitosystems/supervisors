// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/SignatureVerifier.cs (feature 0001, ADR-0007), over System.IO rather than
// Setup's host, refusing with a BundleException, and returning the key rather than logging it.
// The ADRs it names are cogito2's.

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// Verifies a bundle's origin, then its contents (ADR-0282): <c>SHA256SUMS.sig</c> must be a signature over
/// <c>SHA256SUMS</c> by one of the compiled <see cref="BundleKeys"/>, and then every file must match <c>SHA256SUMS</c>.
/// The manifest is read after, by the caller (<see cref="BundleLayout.Read"/>). There is no bypass: the keys are
/// <see cref="BundleKeys.All"/>, and only the tests construct a verifier with theirs.
/// </summary>
public sealed class SignatureVerifier : IBundleVerifier
{
    private readonly IReadOnlyList<BundleKey> keys;

    /// <summary>The tests' door: a verifier trusting keys they generated.</summary>
    internal SignatureVerifier(IReadOnlyList<BundleKey> keys) => this.keys = keys;

    /// <summary>The verifier trusting the released bundle keys, and those alone.</summary>
    public static SignatureVerifier Default { get; } = new(BundleKeys.All);

    /// <inheritdoc />
    public string Verify(string folder)
    {
        // read once and never again: the checksums verified below are these bytes, the ones the signature covers
        var sums = Checksums.ReadBytes(folder);

        var signature = Path.Join(folder, BundleSignature.FileName);
        if (!File.Exists(signature) || BundleFiles.IsLink(signature))
        {
            throw new BundleException($"The bundle is not signed: it has no {BundleSignature.FileName}.");
        }

        if (BundleSignature.VerifyingKey(sums, File.ReadAllBytes(signature), this.keys) is not { } key)
        {
            throw new BundleException($"The bundle's signature is not Cogito's: {BundleSignature.FileName} is verified by no bundle key this supervisor holds.");
        }

        Checksums.Verify(folder, Checksums.Parse(Path.Join(folder, Checksums.FileName), sums));
        return key;
    }
}
