using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>The supervisor's login (R10): an Ed25519 key made in memory, registered for an hour, renewed before it ends.</summary>
public sealed class OsLoginKeysTests
{
    private readonly FakeGcpCloud cloud = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task AKeyIsRegisteredForAnHourAtItsFirstUseAndKeptWhileItLasts()
    {
        var keys = new OsLoginKeys(this.cloud, this.logger, this.time);

        var (first, user) = await keys.CurrentAsync(CancellationToken.None);
        this.time.Advance(TimeSpan.FromMinutes(30));
        var (again, _) = await keys.CurrentAsync(CancellationToken.None);

        await Assert.That(user).IsEqualTo(FakeGcpCloud.User);
        await Assert.That(again).IsSameReferenceAs(first);
        await Assert.That(this.cloud.LoginKeys).IsEquivalentTo([(first.OpenSsh, TimeSpan.FromHours(1))]);
        await Assert.That(first.OpenSsh).StartsWith("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI");
        await Assert.That(first.OpenSsh).EndsWith(" cogito-supervisor");
    }

    // Scenario: The login key is renewed before it expires
    [Test]
    public async Task TheLoginKeyIsRenewedBeforeItExpires()
    {
        var keys = new OsLoginKeys(this.cloud, this.logger, this.time);
        var (first, _) = await keys.CurrentAsync(CancellationToken.None);

        this.time.Advance(TimeSpan.FromMinutes(55));
        var (renewed, _) = await keys.CurrentAsync(CancellationToken.None);

        await Assert.That(renewed).IsNotSameReferenceAs(first);
        await Assert.That(this.cloud.LoginKeys.Select(key => key.PublicKey)).IsEquivalentTo([first.OpenSsh, renewed.OpenSsh]);
        await Assert.That(this.cloud.LoginKeys.All(key => key.Lifetime == TimeSpan.FromHours(1))).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AKeyRenewedAfterItExpiredIsWarnedOf()
    {
        var keys = new OsLoginKeys(this.cloud, this.logger, this.time);
        await keys.CurrentAsync(CancellationToken.None);

        this.time.Advance(TimeSpan.FromHours(2));
        await keys.CurrentAsync(CancellationToken.None);

        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning: The supervisor's OS Login key had expired", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task EachKeyIsNewAndItsPublicHalfIsItsPrivatesOwn()
    {
        var one = LoginKey.Make();
        var two = LoginKey.Make();

        await Assert.That(one.OpenSsh).IsNotEqualTo(two.OpenSsh);
        await Assert.That(one.PrivateKeyData.Length).IsEqualTo(64);
        await Assert.That(one.PrivateKeyData[32..]).IsEquivalentTo(one.Public);
        // SSH.NET reads the key as this public half (SshClientTests logs in with it)
        using var parsed = new Renci.SshNet.Security.ED25519Key(one.PrivateKeyData);
        await Assert.That(parsed.PublicKey).IsEquivalentTo(one.Public);
    }
}
