using System.Buffers.Text;
using System.Security.Cryptography;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Tests;

/// <summary>install-key's answer read, and the held key never shown (feature 0010 R21, R24).</summary>
public sealed class InstallKeyTests
{
    [Test]
    public async Task TheLastJsonLineIsThePublicKey()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = Hpke.PointOf(key);

        var parsed = InstallKey.Parse(["Making an install key.", "{\"public_key\":\"AAAA\"}", "Kept it sealed.", $"{{\"public_key\":\"{Base64Url.EncodeToString(point)}\"}}"]);

        await Assert.That(parsed!.Point.ToArray()).IsEquivalentTo(point);
    }

    [Test]
    [Arguments("{\"public_key\":\"AAAA\"}")]
    [Arguments("{\"public_key\":42}")]
    [Arguments("{\"key\":\"BAAA\"}")]
    [Arguments("{not json")]
    [Arguments("[]")]
    [Arguments("no json at all")]
    public async Task AnythingElseIsNoKey(string line)
    {
        await Assert.That(InstallKey.Parse([line])).IsNull();
    }

    [Test]
    public async Task APointOffTheCurveIsNoKey()
    {
        var point = new byte[65];
        point[0] = 0x04;
        point[64] = 1;

        await Assert.That(InstallKey.Parse([$"{{\"public_key\":\"{Base64Url.EncodeToString(point)}\"}}"])).IsNull();
    }

    [Test]
    public async Task TheInfosNameTheHarnessAndTheOption()
    {
        await Assert.That(InstallKey.ConnectionInfo("0123")).IsEqualTo("cogito-gateway:connection:0123");
        await Assert.That(InstallKey.StoreInfo("0123")).IsEqualTo("cogito-gateway:store:0123");
    }

    [Test]
    public async Task AHeldKeySaysNothingOfItself()
    {
        var held = new HeldKey("c2VjcmV0");

        await Assert.That(held.ToString()).IsEqualTo("HeldKey(redacted)");
        await Assert.That($"{held}").DoesNotContain("c2VjcmV0");
    }
}
