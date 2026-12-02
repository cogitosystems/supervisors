using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Sealing.Tests;

/// <summary>
/// HPKE against RFC 9180's test vectors (appendix A.3: DHKEM(P-256, HKDF-SHA256), HKDF-SHA256, AES-128-GCM, base mode),
/// which pin the KEM and the key schedule; AES-256-GCM, the AEAD every caller uses, differs only in the key's length
/// and the suite's id, and is pinned by round trips and by a vector the browser's implementation reproduces.
/// </summary>
public sealed class HpkeTests
{
    private static readonly Hpke.Aead Aes128Gcm = new(0x0001, 16);
    private static readonly Hpke.Aead Aes256Gcm = new(0x0002, 32);

    private static readonly byte[] Info = Convert.FromHexString("4f6465206f6e2061204772656369616e2055726e");
    private static readonly byte[] EphemeralPublic = Convert.FromHexString(
        "04a92719c6195d5085104f469a8b9814d5838ff72b60501e2c4466e5e67b325ac98536d7b61a1af4b78e5b7f951c0900be863c403ce65c9bfcb9382657222d18c4");

    private static readonly byte[] EphemeralPrivate = Convert.FromHexString("4995788ef4b9d6132b249ce59a77281493eb39af373d236a1fe415cb0c2d7beb");
    private static readonly byte[] RecipientPublic = Convert.FromHexString(
        "04fe8c19ce0905191ebc298a9245792531f26f0cece2460639e8bc39cb7f706a826a779b4cf969b8a0e539c7f62fb3d30ad6aa8f80e30f1d128aafd68a2ce72ea0");

    private static readonly byte[] RecipientPrivate = Convert.FromHexString("f3ce7fdae57e1a310d87f1ebbde6f328be0a99cdbcadf4d6589cf29de4b8ffd2");
    private static readonly byte[] SharedSecret = Convert.FromHexString("c0d26aeab536609a572b07695d933b589dcf363ff9d93c93adea537aeabb8cb8");
    private static readonly byte[] Plaintext = Convert.FromHexString("4265617574792069732074727574682c20747275746820626561757479");
    private static readonly byte[] Aad = Convert.FromHexString("436f756e742d30");

    /// <summary>
    /// The vector both implementations reproduce: the RFC's keys, info, aad and plaintext, sealed with AES-256-GCM.
    /// <c>hpke.test.ts</c> seals the same and must produce these bytes, so a value sealed in the browser opens here.
    /// </summary>
    internal const string Aes256Vector =
        "04a92719c6195d5085104f469a8b9814d5838ff72b60501e2c4466e5e67b325ac98536d7b61a1af4b78e5b7f951c0900be863c403ce65c9bfcb9382657222d18c4"
        + Aes256Ciphertext;

    private const string Aes256Ciphertext = "518c46e6810fbc55362f7d5995b0f54339d93664ca44e5c74d0f289c4f7983b4781b193de04ad3319f177244de";

    [Test]
    public async Task TheKemDerivesTheRfcsSharedSecret()
    {
        using var ephemeral = Key(EphemeralPrivate, EphemeralPublic);
        using var recipient = Key(RecipientPrivate, RecipientPublic);
        using var recipientPublic = recipient.PublicKey;

        var dh = ephemeral.DeriveRawSecretAgreement(recipientPublic);
        var sharedSecret = Hpke.ExtractAndExpand(dh, EphemeralPublic, RecipientPublic);

        await Assert.That(Convert.ToHexStringLower(sharedSecret)).IsEqualTo(Convert.ToHexStringLower(SharedSecret));
    }

    [Test]
    public async Task TheKeyScheduleDerivesTheRfcsKeyAndNonce()
    {
        var (key, nonce) = Hpke.KeySchedule(SharedSecret, Info, Aes128Gcm);

        await Assert.That(Convert.ToHexStringLower(key)).IsEqualTo("868c066ef58aae6dc589b6cfdd18f97e");
        await Assert.That(Convert.ToHexStringLower(nonce)).IsEqualTo("4e0bc5018beba4bf004cca59");
    }

    [Test]
    public async Task SealingWithTheRfcsEphemeralKeyGivesTheRfcsCiphertext()
    {
        using var ephemeral = Key(EphemeralPrivate, EphemeralPublic);

        var sealedValue = Hpke.Seal(ephemeral, RecipientPublic, Info, Aad, Plaintext, Aes128Gcm);

        await Assert.That(Convert.ToHexStringLower(sealedValue)).IsEqualTo(
            Convert.ToHexStringLower(EphemeralPublic) + "5ad590bb8baa577f8619db35a36311226a896e7342a6d836d8b7bcd2f20b6c7f9076ac232e3ab2523f39513434");
    }

    [Test]
    public async Task TheRfcsCiphertextOpens()
    {
        using var recipient = Key(RecipientPrivate, RecipientPublic);
        byte[] sealedValue =
        [
            .. EphemeralPublic,
            .. Convert.FromHexString("5ad590bb8baa577f8619db35a36311226a896e7342a6d836d8b7bcd2f20b6c7f9076ac232e3ab2523f39513434"),
        ];

        var opened = Hpke.Open(recipient, Info, Aad, sealedValue, Aes128Gcm);

        await Assert.That(Convert.ToHexStringLower(opened)).IsEqualTo(Convert.ToHexStringLower(Plaintext));
    }

    [Test]
    public async Task TheVectorSharedWithTheBrowserIsWhatSealingGivesAndOpens()
    {
        using var ephemeral = Key(EphemeralPrivate, EphemeralPublic);
        using var recipient = Key(RecipientPrivate, RecipientPublic);

        var sealedValue = Hpke.Seal(ephemeral, RecipientPublic, Info, Aad, Plaintext, Aes256Gcm);

        await Assert.That(Convert.ToHexStringLower(sealedValue)).IsEqualTo(Aes256Vector);
        await Assert.That(Hpke.Open(recipient, Info, Aad, Convert.FromHexString(Aes256Vector))).IsEquivalentTo(Plaintext);
    }

    [Test]
    public async Task AValueSealedToAKeyOpensWithIt()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var value = RandomNumberGenerator.GetBytes(32);

        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), "info"u8, [], value);

        await Assert.That(sealedValue.Length).IsEqualTo(value.Length + Hpke.Overhead);
        await Assert.That(Hpke.Open(recipient, "info"u8, [], sealedValue)).IsEquivalentTo(value);
    }

    [Test]
    public async Task TwoSealsOfOneValueDiffer()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = Hpke.PointOf(recipient);

        var first = Hpke.Seal(point, "info"u8, [], "value"u8);
        var second = Hpke.Seal(point, "info"u8, [], "value"u8);

        await Assert.That(Convert.ToHexString(first)).IsNotEqualTo(Convert.ToHexString(second));
    }

    [Test]
    public async Task AnEmptyValueSealsAndOpens()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), "info"u8, [], []);

        await Assert.That(Hpke.Open(recipient, "info"u8, [], sealedValue)).IsEmpty();
    }

    [Test]
    public async Task AValueDoesNotOpenUnderAnotherInfo()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), SealingInfo.Secret("tenant", Guid.NewGuid(), "A", 1), [], "value"u8);

        await Assert.That(() => Hpke.Open(recipient, SealingInfo.Secret("tenant", Guid.NewGuid(), "A", 1), [], sealedValue))
            .Throws<CryptographicException>();
    }

    [Test]
    public async Task AValueDoesNotOpenUnderAnotherAad()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), "info"u8, "one"u8, "value"u8);

        await Assert.That(() => Hpke.Open(recipient, "info"u8, "two"u8, sealedValue)).Throws<CryptographicException>();
    }

    [Test]
    public async Task AValueDoesNotOpenWithAnotherKey()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), "info"u8, [], "value"u8);

        await Assert.That(() => Hpke.Open(other, "info"u8, [], sealedValue)).Throws<CryptographicException>();
    }

    [Test]
    public async Task AChangedCiphertextDoesNotOpen()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sealedValue = Hpke.Seal(Hpke.PointOf(recipient), "info"u8, [], "value"u8);
        sealedValue[Hpke.PointSize] ^= 0x01;

        await Assert.That(() => Hpke.Open(recipient, "info"u8, [], sealedValue)).Throws<CryptographicException>();
    }

    [Test]
    public async Task WhatIsTooShortToBeSealedIsRefused()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        await Assert.That(() => Hpke.Open(recipient, "info"u8, [], new byte[Hpke.Overhead - 1])).Throws<CryptographicException>();
    }

    [Test]
    public async Task ARecipientThatIsNotAPointOnTheCurveIsRefused()
    {
        var point = new byte[Hpke.PointSize];
        point[0] = 0x04;
        point[64] = 0x01;

        await Assert.That(() => Hpke.Seal(point, "info"u8, [], "value"u8)).Throws<CryptographicException>();
        await Assert.That(() => Hpke.Seal(new byte[10], "info"u8, [], "value"u8)).Throws<CryptographicException>();
    }

    [Test]
    public async Task ASubjectPublicKeyInfoGivesItsPoint()
    {
        using var recipient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var point = Hpke.PointOfSpki(recipient.ExportSubjectPublicKeyInfo());

        await Assert.That(point).IsEquivalentTo(Hpke.PointOf(recipient));
    }

    [Test]
    public async Task AKeyOfAnotherCurveIsNotASealingKey()
    {
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var spki = other.ExportSubjectPublicKeyInfo();

        await Assert.That(() => Hpke.PointOfSpki(spki)).Throws<CryptographicException>();
        await Assert.That(() => Hpke.PointOfSpki(Encoding.UTF8.GetBytes("not a key"))).Throws<CryptographicException>();
    }

    private static ECDiffieHellman Key(byte[] d, byte[] point) =>
        ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = d,
            Q = new ECPoint { X = point[1..33], Y = point[33..] },
        });
}
