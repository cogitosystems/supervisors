// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/BundleKeys.cs (feature 0001, ADR-0007), less where the private half is held.
// The ADRs it names are cogito2's.

namespace Cogito.Supervisor.Bundles;

/// <summary>A bundle key's public half: its id, and a SubjectPublicKeyInfo PEM of an ECDSA P-256 key (ADR-0282).</summary>
internal sealed record BundleKey(string Id, string Pem);

/// <summary>
/// The keys a bundle may be signed by, compiled in (ADR-0282): the same list Setup compiles in, and the whole trust root.
/// Nothing on a machine adds to it. A key is added before any bundle is signed with it, and a retired one is removed
/// only once nothing it signed is installable; cogito2's rotation adds or retires it here as well as in Setup, or a
/// bundle signed with a new key is refused here (this repository's ADR-0007).
/// </summary>
internal static class BundleKeys
{
    // bundle-1: the first key.
    public static IReadOnlyList<BundleKey> All { get; } =
    [
        new(
            "bundle-1",
            """
            -----BEGIN PUBLIC KEY-----
            MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEBMeWDdXDd5etn0xyoUBqerWj7nJ/
            F8rlzj4AW+Eyo7/7NO6OKbywVfqY0H/+8KM9fcrXegJy8X6m8yRl0Opbfg==
            -----END PUBLIC KEY-----
            """),
    ];
}
