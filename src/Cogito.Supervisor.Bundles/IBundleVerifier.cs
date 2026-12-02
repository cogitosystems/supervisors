// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/IBundleVerifier.cs (feature 0001, ADR-0007), over System.IO rather than
// Setup's host, and saying which key signed rather than logging it. The ADRs it names are cogito2's.

namespace Cogito.Supervisor.Bundles;

/// <summary>What says an extracted bundle may be used (ADR-0278): <see cref="SignatureVerifier"/> (ADR-0282).</summary>
public interface IBundleVerifier
{
    /// <summary>
    /// Verifies the bundle extracted in <paramref name="folder"/>, returning the id of the key that signed it, or throwing
    /// a <see cref="BundleException"/> that refuses it.
    /// </summary>
    string Verify(string folder);
}
