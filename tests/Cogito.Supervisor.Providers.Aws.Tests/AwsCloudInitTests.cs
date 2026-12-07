using System.Security.Cryptography;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>
/// A harness instance's user data (R8, ADR-0057): the SSM Agent for its region and architecture, its signature checked
/// with gpgv (installed from Debian's archive) against AWS's key before it is installed, then the bundle as azure's; no
/// credential.
/// </summary>
public sealed class AwsCloudInitTests
{
    private static readonly WorkBundle Bundle = new("linux-arm64", Assignments.Address("1.2.0", "linux-arm64"), Assignments.Sha256("1.2.0", "linux-arm64"));

    [Test]
    public async Task TheAgentIsFetchedCheckedThenInstalledBeforeTheBundle()
    {
        var data = AwsCloudInit.Render(Bundle, "eu-west-1", "arm64");
        var lines = data.Split('\n');

        int At(string start) => Array.FindIndex(lines, line => line.StartsWith(start, StringComparison.Ordinal));

        await Assert.That(lines[0]).IsEqualTo("#!/bin/sh");
        await Assert.That(data).Contains("https://s3.eu-west-1.amazonaws.com/amazon-ssm-eu-west-1/latest/debian_arm64/amazon-ssm-agent.deb\n");
        await Assert.That(data).Contains("amazon-ssm-agent.deb.sig\" https://s3.eu-west-1.amazonaws.com/amazon-ssm-eu-west-1/latest/debian_arm64/amazon-ssm-agent.deb.sig\n");
        await Assert.That(At("set -eu")).IsLessThan(At("ssm=$(mktemp -d)"));
        await Assert.That(At("gpgv --keyring")).IsGreaterThan(At("KEY"));
        await Assert.That(At("gpgv --keyring")).IsGreaterThan(At("DEBIAN_FRONTEND=noninteractive apt-get"));
        await Assert.That(At("dpkg -i")).IsGreaterThan(At("gpgv --keyring"));
        await Assert.That(At("systemctl enable --now amazon-ssm-agent")).IsGreaterThan(At("dpkg -i"));
        await Assert.That(At("url=")).IsGreaterThan(At("systemctl enable --now amazon-ssm-agent"));
        await Assert.That(data).Contains(Bundle.Sha256);
        await Assert.That(data).DoesNotContain("\r");
    }

    // Debian 13 carries no gpgv, and sqv refuses AWS's key (its self-signature is SHA-1): gpgv comes from Debian's archive,
    // after an update, as the image's package lists are empty.
    [Test]
    public async Task GpgvIsInstalledFromDebianBeforeTheCheck()
    {
        var steps = AwsCloudInit.Steps("eu-central-2", "x64").Split('\n');

        var update = Array.FindIndex(steps, line => line.StartsWith("apt-get ", StringComparison.Ordinal) && line.EndsWith(" update", StringComparison.Ordinal));
        var install = Array.FindIndex(steps, line => line.Contains(" install -y --no-install-recommends gpgv", StringComparison.Ordinal));
        await Assert.That(update).IsGreaterThanOrEqualTo(0);
        await Assert.That(install).IsGreaterThan(update);
        await Assert.That(Array.FindIndex(steps, line => line.StartsWith("gpgv ", StringComparison.Ordinal))).IsGreaterThan(install);
        await Assert.That(steps).DoesNotContain(line => line.StartsWith("sqv ", StringComparison.Ordinal));
    }

    [Test]
    public async Task AnX64InstanceGetsTheAmd64Package() =>
        await Assert.That(AwsCloudInit.Steps("us-east-2", "x64")).Contains("amazon-ssm-us-east-2/latest/debian_amd64/amazon-ssm-agent.deb");

    // The key carried is the one AWS's documentation publishes: its fingerprint, the SHA-1 of its v4 public key packet.
    [Test]
    public async Task TheSigningKeyIsAwssByItsFingerprint()
    {
        var packet = Convert.FromBase64String(AwsCloudInit.SigningKey);

        // an old-format public key packet (tag 6) with a two-byte length
        await Assert.That(packet[0]).IsEqualTo((byte)0x99);
        var length = (packet[1] << 8) | packet[2];
        var hashed = new byte[3 + length];
        hashed[0] = 0x99;
        hashed[1] = packet[1];
        hashed[2] = packet[2];
        Array.Copy(packet, 3, hashed, 3, length);

        await Assert.That(Convert.ToHexString(SHA1.HashData(hashed))).IsEqualTo(AwsCloudInit.SigningKeyFingerprint);
    }

    // The heredoc gives base64 -d the key alone, each line unindented.
    [Test]
    public async Task TheKeysLinesAreWrittenAsTheyAre()
    {
        var steps = AwsCloudInit.Steps("eu-west-1", "arm64").Split('\n');
        var from = Array.IndexOf(steps, "base64 -d > \"$ssm/ssm-agent.gpg\" <<'KEY'") + 1;
        var to = Array.IndexOf(steps, "KEY");

        await Assert.That(string.Join('\n', steps[from..to])).IsEqualTo(AwsCloudInit.SigningKey.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task ItHoldsNoCredential()
    {
        var data = AwsCloudInit.Render(Bundle, "eu-west-1", "arm64");

        await Assert.That(data).DoesNotContain(FakeWork.Key);
        await Assert.That(data).DoesNotContain("AWS_SECRET_ACCESS_KEY");
        await Assert.That(data).DoesNotContain("secretsmanager");
    }
}
