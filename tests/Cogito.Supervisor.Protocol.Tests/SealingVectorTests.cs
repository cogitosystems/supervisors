using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The client seals and opens as <c>vectors/sealing.json</c> says (feature 0002 R3, R4; <c>sealing.md</c>).</summary>
public sealed class SealingVectorTests : IDisposable
{
    private static readonly System.Text.Json.JsonElement Vector = Protocol.Vector("sealing");

    private readonly ECDiffieHellman recipient = ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        D = Bytes("recipient", "private_key"),
        Q = new ECPoint { X = Bytes("recipient", "public_key")[1..33], Y = Bytes("recipient", "public_key")[33..] },
    });

    private static byte[] Info => Encoding.UTF8.GetBytes(Vector.GetProperty("info").GetString()!);

    private static byte[] Aad => Encoding.UTF8.GetBytes(Vector.GetProperty("aad").GetString()!);

    [Test]
    public async Task TheSuiteIsTheClients()
    {
        await Assert.That(Vector.GetProperty("kem_id").GetInt32()).IsEqualTo(0x0010);
        await Assert.That(Vector.GetProperty("kdf_id").GetInt32()).IsEqualTo(0x0001);
        await Assert.That(Vector.GetProperty("aead_id").GetInt32()).IsEqualTo(0x0002);
        await Assert.That(Hpke.PointOf(this.recipient)).IsEquivalentTo(Bytes("recipient", "public_key"));
    }

    [Test]
    public async Task TheInfoIsAStoreKeysAsTheClientBindsIt()
    {
        // cogito2-store-key|{tenant}|{id:N}
        var parts = Vector.GetProperty("info").GetString()!.Split('|');

        await Assert.That(SealingInfo.StoreKey(parts[1], Guid.ParseExact(parts[2], "N"))).IsEquivalentTo(Info);
    }

    [Test]
    public async Task TheClientOpensTheVectorsSealedMessage()
    {
        var opened = Hpke.Open(this.recipient, Info, Aad, Bytes("sealed"));

        await Assert.That(opened).IsEquivalentTo(Bytes("plaintext"));
    }

    [Test]
    public async Task WhatTheClientSealsToTheRecipientOpensWithItsPrivateKey()
    {
        var sealedValue = Hpke.Seal(Bytes("recipient", "public_key"), Info, Aad, Bytes("plaintext"));

        await Assert.That(sealedValue).IsNotEquivalentTo(Bytes("sealed"));
        await Assert.That(Hpke.Open(this.recipient, Info, Aad, sealedValue)).IsEquivalentTo(Bytes("plaintext"));
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(Hpke.PointSize)]
    [Arguments(-1)]
    public async Task AMessageWithOneByteChangedIsRefused(int at)
    {
        var tampered = Bytes("sealed");
        tampered[at < 0 ? tampered.Length + at : at] ^= 0x01;

        await Assert.That(() => Hpke.Open(this.recipient, Info, Aad, tampered)).Throws<CryptographicException>();
    }

    [Test]
    public async Task AnotherInfoIsRefused()
    {
        await Assert.That(() => Hpke.Open(this.recipient, Encoding.UTF8.GetBytes("cogito2-connection-key|test-tenant|0f8e7d6c5b4a49388271605f4e3d2c1b"), Aad, Bytes("sealed")))
            .Throws<CryptographicException>();
    }

    public void Dispose() => this.recipient.Dispose();

    private static byte[] Bytes(params string[] path)
    {
        var element = Vector;
        foreach (var name in path)
        {
            element = element.GetProperty(name);
        }

        return Base64Url.DecodeFromChars(element.GetString());
    }
}
