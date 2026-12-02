using System.Security.Cryptography;
using System.Text;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>Identity keypair generation, persistence via the real secret store, and signing (ADR-0004).</summary>
public sealed class IdentityKeyTests : EnrollmentTestBase
{
    private const string NodeId = "node-xyz";

    // The client is store-agnostic (it deals in strings): the host wires load/save. These tests exercise
    // that wiring against the real encrypted store, the same way the harness and supervisor hosts do.
    private static IdentityKey LoadOrCreate(ISecretsStore store) =>
        IdentityKey.LoadOrCreate(() => store.Get(IdentityKeyName), key => store.Set(IdentityKeyName, key));

    [Test]
    public async Task A_fresh_identity_generates_and_persists_its_private_key()
    {
        using var store = this.OpenStore();

        using var identity = LoadOrCreate(store);

        await Assert.That(identity.PublicKeySpki).IsNotEmpty();
        await Assert.That(store.Get(IdentityKeyName)).IsNotNull();
    }

    [Test]
    public async Task A_reloaded_identity_keeps_the_same_key_across_a_reboot()
    {
        string firstPublicKey;
        using (var store = this.OpenStore())
        using (var identity = LoadOrCreate(store))
        {
            firstPublicKey = identity.PublicKeySpki;
        }

        // Reopen the persisted store (simulates a reboot) and load the existing key.
        using var reopened = this.OpenStore();
        using var reloaded = LoadOrCreate(reopened);

        await Assert.That(reloaded.PublicKeySpki).IsEqualTo(firstPublicKey);
    }

    // An exported private key rehydrates to the same identity, without any store involved.
    [Test]
    public async Task An_exported_private_key_round_trips_through_FromPrivateKey()
    {
        using var original = IdentityKey.Create();

        using var rehydrated = IdentityKey.FromPrivateKey(original.ExportPrivateKey());

        await Assert.That(rehydrated.PublicKeySpki).IsEqualTo(original.PublicKeySpki);
    }

    [Test]
    public async Task A_signed_assertion_verifies_against_the_exported_public_key()
    {
        using var store = this.OpenStore();
        using var identity = LoadOrCreate(store);
        var timestamp = new DateTimeOffset(2026, 7, 9, 12, 0, 0, TimeSpan.Zero);

        var signature = Convert.FromBase64String(identity.Sign(NodeId, timestamp));

        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(identity.PublicKeySpki), out _);
        var assertion = Encoding.UTF8.GetBytes($"{NodeId}\n{timestamp.UtcDateTime:O}");
        var ok = verifier.VerifyData(
            assertion, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        await Assert.That(ok).IsTrue();
    }

    [Test]
    public async Task Signatures_are_bound_to_the_timestamp()
    {
        using var store = this.OpenStore();
        using var identity = LoadOrCreate(store);
        var t1 = new DateTimeOffset(2026, 7, 9, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1 + TimeSpan.FromSeconds(1);

        await Assert.That(identity.Sign(NodeId, t1)).IsNotEqualTo(identity.Sign(NodeId, t2));
    }

    // Regression (ADR-0009): an enrolled harness written by the pre-refactor code stored its
    // PKCS#8 key under "harness-private-key". After the node-neutral extraction, LoadOrCreate
    // for the harness descriptor must find that existing key rather than silently generating a
    // new one (which would wedge the harness on 401 until an operator re-issued a token).
    [Test]
    public async Task A_key_persisted_under_the_harness_name_is_loaded_not_regenerated()
    {
        string expectedPublicKey;
        using (var seed = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        using (var store = this.OpenStore())
        {
            store.Set(IdentityKeyName, Convert.ToBase64String(seed.ExportPkcs8PrivateKey()));
            expectedPublicKey = Convert.ToBase64String(seed.ExportSubjectPublicKeyInfo());
        }

        using var reopened = this.OpenStore();
        using var identity = LoadOrCreate(reopened);

        await Assert.That(identity.PublicKeySpki).IsEqualTo(expectedPublicKey);
        // No new key was generated: the store still holds exactly the one seeded key.
        await Assert.That(reopened.Names.Count).IsEqualTo(1);
    }
}
