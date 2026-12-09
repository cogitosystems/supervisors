using System.Security.Cryptography;
using System.Text;
using Build;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.Install.Tests;

/// <summary>
/// The installer (feature 0012 R3; ADR-0017), run as the one line runs it, as root in a fresh container, against a
/// stand-in download host whose releases are signed with a test key. The installer carries two keys, an unrelated one
/// first, so that one of several verifying is enough.
/// </summary>
[RunOn(OS.Linux)]
public sealed class InstallerTests
{
    private const string Key = "the-connection-key";

    private static readonly ECDsa Signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static readonly ECDsa Unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static readonly ECDsa Stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private StandInHost host = null!;

    [Before(Test)]
    public async Task StartHostAsync()
    {
        this.host = await StandInHost.StartAsync();
        InstallerKey[] keys = [new("test-unrelated", Unrelated.ExportSubjectPublicKeyInfoPem()), new("test-signing", Signing.ExportSubjectPublicKeyInfoPem())];
        this.host.Serve("supervisor/install.sh", Encoding.UTF8.GetBytes(InstallScript.Write(InstallScript.TemplateAt(Repository.Root()), keys, this.host.Address)));
    }

    [After(Test)]
    public async Task StopHostAsync() => await this.host.DisposeAsync();

    [Test]
    public async Task ItInstallsTheLatest()
    {
        this.Publish(Signed("1.1.0"), Signed("1.2.0"), Signed("1.3.0-rc.1"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await Assert.That(installed.ExitCode).IsEqualTo(0).Because(installed.ToString());
        await Assert.That(installed.Files).IsEquivalentTo(
            new[] { "appsettings.json", "cogito-supervisor", "inputs.json", "installed-with", "SHA256SUMS", "SHA256SUMS.sig", "supervisor.sh" }.Select(name => $"/opt/cogito-supervisor/1.2.0/{name}"));
        await Assert.That(installed.InstalledWith).IsEquivalentTo(["install", "--data", "/var/lib/cogito/supervisor", "--key", Key], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        // the connection key goes to supervisor.sh install alone
        await Assert.That(installed.Output + installed.Error).DoesNotContain(Key);
    }

    [Test]
    public async Task ItInstallsTheVersionNamed()
    {
        this.Publish(Signed("1.1.0"), Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--version", "1.1.0", "--key", Key, "--data", "/srv/supervisor", "--unit", "edge-2"]);

        await Assert.That(installed.ExitCode).IsEqualTo(0).Because(installed.ToString());
        await Assert.That(installed.Files).Contains("/opt/cogito-supervisor/1.1.0/cogito-supervisor");
        await Assert.That(installed.Files.Any(file => file.StartsWith("/opt/cogito-supervisor/1.2.0/", StringComparison.Ordinal))).IsFalse();
        await Assert.That(installed.InstalledWith).IsEquivalentTo(
            ["install", "--data", "/srv/supervisor", "--key", Key, "--unit", "edge-2"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATamperedArchiveIsRefused()
    {
        // signed, then changed, both the file and its line in SHA256SUMS: only the signature tells
        var release = Signed("1.2.0");
        release.Files["cogito-supervisor"] = "#!/bin/sh\necho something else\n"u8.ToArray();
        release.Files["SHA256SUMS"] = Encoding.UTF8.GetBytes(string.Concat(
            release.Files.Where(file => file.Key is not ("SHA256SUMS" or "SHA256SUMS.sig"))
                .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n")));
        this.Publish(release);

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, "signature doesn't verify");
    }

    [Test]
    public async Task AnArchiveSignedByAKeyServedBesideItIsRefused()
    {
        var release = new OfficialRelease("1.2.0", InstallerContainer.ThisMachine).Sign(Stranger);
        this.Publish(release);
        this.host.Serve("supervisor/local/1.2.0/bundle.pem", Encoding.UTF8.GetBytes(Stranger.ExportSubjectPublicKeyInfoPem()));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, "signature doesn't verify");
        await Assert.That(this.host.Requested).DoesNotContain("supervisor/local/1.2.0/bundle.pem");
    }

    [Test]
    public async Task AnArchiveWhoseDigestIsNotTheIndexsIsRefusedBeforeItIsExtracted()
    {
        var release = Signed("1.2.0");
        this.Publish([release], _ => new string('0', 64));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, $"not {new string('0', 64)} as the index lists it");
    }

    [Test]
    public async Task AFileThatDoesntMatchSha256SumsIsRefused()
    {
        var release = Signed("1.2.0");
        release.Files["appsettings.json"] = "{ \"changed\": true }\n"u8.ToArray();
        this.Publish(release);

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, "doesn't match its SHA256SUMS");
    }

    [Test]
    public async Task AFileSha256SumsDoesntListIsRefused()
    {
        var release = Signed("1.2.0");
        release.Files["extra.sh"] = "#!/bin/sh\n"u8.ToArray();
        this.Publish(release);

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, "holds extra.sh, which its SHA256SUMS doesn't list");
    }

    [Test]
    public async Task ItRefusesToRunAsAnyoneButRoot()
    {
        this.Publish(Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key], user: "1000");

        await RefusedAsync(installed, "must run as root");
        await Assert.That(this.host.Requested).DoesNotContain("supervisor/index.json");
    }

    [Test]
    public async Task ItRefusesARidWithNoRelease()
    {
        this.Publish(new OfficialRelease("1.2.0", InstallerContainer.OtherMachine).Sign(Signing));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key]);

        await RefusedAsync(installed, $"there's no local supervisor for {InstallerContainer.ThisMachine}");
    }

    [Test]
    public async Task ItRefusesAVersionThereIsNoReleaseOf()
    {
        this.Publish(Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--version", "1.1.0", "--key", Key]);

        await RefusedAsync(installed, $"there's no local supervisor 1.1.0 for {InstallerContainer.ThisMachine}");
    }

    [Test]
    public async Task ItRefusesWithoutOpenssl()
    {
        this.Publish(Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key], before: "rm \"$(command -v openssl)\"");

        await RefusedAsync(installed, "openssl isn't installed");
        await Assert.That(this.host.Requested).DoesNotContain("supervisor/index.json");
    }

    [Test]
    public async Task ItRefusesWithoutSystemd()
    {
        this.Publish(Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, ["--key", Key], before: "rmdir /run/systemd/system");

        await RefusedAsync(installed, "isn't running systemd");
    }

    [Test]
    public async Task ItRefusesWithoutAConnectionKey()
    {
        this.Publish(Signed("1.2.0"));

        var installed = await InstallerContainer.RunAsync(this.host, []);

        await RefusedAsync(installed, "needs --key");
    }

    private static OfficialRelease Signed(string version) => new OfficialRelease(version, InstallerContainer.ThisMachine).Sign(Signing);

    // refused, naming why, with nothing installed
    private static async Task RefusedAsync(Installed installed, string why)
    {
        await Assert.That(installed.ExitCode).IsEqualTo(1).Because(installed.ToString());
        await Assert.That(installed.Error).Contains(why).Because(installed.ToString());
        await Assert.That(installed.Files).IsEmpty().Because(installed.ToString());
        await Assert.That(installed.InstalledWith).IsNull();
    }

    private void Publish(params OfficialRelease[] releases) => this.Publish(releases, null);

    private void Publish(IEnumerable<OfficialRelease> releases, Func<OfficialRelease, string>? sha256)
    {
        var archives = releases.Select(release => (Release: release, Archive: release.Archive())).ToList();
        foreach (var (release, archive) in archives)
        {
            this.host.Serve($"supervisor/{release.Path}", archive);
        }

        this.host.Serve("supervisor/index.json", OfficialRelease.Index(archives, sha256));
    }
}
