using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Sealing.Tests;

/// <summary>The canonical string a node signs for a request (ADR-0270), which the platform reproduces byte for byte.</summary>
public sealed class SignedRequestTests
{
    private static readonly Guid Id = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Test]
    public async Task TheCanonicalStringIsPurposeIdTimestampAndTheBodysHash()
    {
        var canonical = Encoding.UTF8.GetString(SignedRequest.Canonical(Purposes.StoreKey, Id, 1790000000, "{}"u8));

        // base64url(SHA-256("{}"))
        await Assert.That(canonical).IsEqualTo(
            "cogito2-store-key\n0f8fad5bd9cb469fa16570867728950e\n1790000000\nRBNvo1WzZ4oRRq0W9-hknpT7T8If536DEMBg9hyq_4o");
    }

    [Test]
    public async Task AnEmptyBodyIsHashedAsEmpty()
    {
        var canonical = Encoding.UTF8.GetString(SignedRequest.Canonical(Purposes.Events, Id, 1, []));

        await Assert.That(canonical).IsEqualTo(
            "cogito2-events\n0f8fad5bd9cb469fa16570867728950e\n1\n47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU");
        await Assert.That(SignedRequest.HashOf([])).IsEqualTo("47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU");
    }

    [Test]
    public async Task ASignatureVerifiesOverTheCanonicalStringAndNoOther()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var body = "{\"ephemeral_key\":\"abc\"}"u8.ToArray();

        var signature = Base64Url.DecodeFromChars(SignedRequest.Sign(key, Purposes.StoreKey, Id, 100, body));

        await Assert.That(Verifies(key, signature, Purposes.StoreKey, Id, 100, body)).IsTrue();
        await Assert.That(Verifies(key, signature, Purposes.Secrets, Id, 100, body)).IsFalse();
        await Assert.That(Verifies(key, signature, Purposes.StoreKey, Guid.NewGuid(), 100, body)).IsFalse();
        await Assert.That(Verifies(key, signature, Purposes.StoreKey, Id, 101, body)).IsFalse();
        await Assert.That(Verifies(key, signature, Purposes.StoreKey, Id, 100, "{}"u8.ToArray())).IsFalse();
    }

    [Test]
    public async Task EveryPurposeIsItsOwn()
    {
        string[] purposes = [Purposes.StoreKey, Purposes.Events, Purposes.SecretsReport, Purposes.Secrets, Purposes.SecretsAck];

        await Assert.That(purposes.Distinct().Count()).IsEqualTo(purposes.Length);
    }

    [Test]
    public async Task TheSealingInfosNameWhatTheyBind()
    {
        await Assert.That(Encoding.UTF8.GetString(SealingInfo.StoreKey("acme", Id)))
            .IsEqualTo("cogito2-store-key|acme|0f8fad5bd9cb469fa16570867728950e");
        await Assert.That(Encoding.UTF8.GetString(SealingInfo.Secret("acme", Id, "OPENROUTER_KEY", 2)))
            .IsEqualTo("cogito2-secret|acme|0f8fad5bd9cb469fa16570867728950e|OPENROUTER_KEY|2");
    }

    private static bool Verifies(ECDsa key, byte[] signature, string purpose, Guid id, long timestamp, byte[] body) =>
        key.VerifyData(SignedRequest.Canonical(purpose, id, timestamp, body), signature, HashAlgorithmName.SHA256, SignedRequest.SignatureFormat);
}
