using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary><c>uninstall</c> (R9, ADR-0264) against a fake machine: the service, its unit and credential go; the data stays unless asked.</summary>
public sealed class UninstallTests : InstallerTestBase
{
    [Test]
    public async Task ItStopsTheServiceAndDeletesItsUnitAndCredentialAndKeepsTheData()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);
        this.Host.Commands.Clear();

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(string.Join('\n', this.Host.Lines)).IsEqualTo("systemctl disable --now cogito-supervisor\nsystemctl daemon-reload");
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.DeletedDirectories).IsEmpty();
        await Assert.That(File.Exists(this.StorePath)).IsTrue();
        await Assert.That(this.Output.ToString()).Contains($"Its data folder, {this.Data}, is kept");
    }

    // Feature 0025, Scenario: Uninstalling a weak host and keeping its data; Feature 0030, Scenario: Uninstall: its sealed
    // identity goes with its unit
    [Test]
    public async Task AWeakHostLosesItsUnitSealedIdentityRuleAndLauncherAndKeepsADataFolderOnlyAConnectionKeyOpens()
    {
        await this.InstallAsync(key: ConnectionKey(Guid.NewGuid().ToString("N")));
        await Assert.That(this.Host.Files.ContainsKey(IdentityPath)).IsTrue();
        this.Host.Commands.Clear();

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(string.Join('\n', this.Host.Lines)).IsEqualTo("systemctl disable --now cogito-supervisor\nsystemctl daemon-reload");
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.Files.ContainsKey(IdentityPath)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(this.Data, "identity.json"))).IsFalse();
        await Assert.That(this.Output.ToString()).Contains("Removed cogito-supervisor.service and its sealed identity.");
        await Assert.That(this.Output.ToString()).DoesNotContain("sealed store key");
        await Assert.That(this.Output.ToString()).Contains($"Its data folder, {this.Data}, is kept. It opens again only with a connection key for the same supervisor");
        await Assert.That(this.Output.ToString()).DoesNotContain("--store-key -");
    }

    [Test]
    public async Task WithDeleteDataTheDataFolderReadFromTheUnitGoesToo()
    {
        await this.InstallAsync();

        var exitCode = await this.UninstallAsync(deleteData: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.DeletedDirectories.Single()).IsEqualTo(this.Data);
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
        await Assert.That(this.Written).IsEmpty();
    }

    [Test]
    public async Task WithNothingInstalledItSaysSoAndSucceeds()
    {
        var exitCode = await this.UninstallAsync(deleteData: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).Contains("cogito-supervisor is not installed");
        await Assert.That(this.Host.Commands).IsEmpty();
        await Assert.That(this.Host.DeletedDirectories).IsEmpty();
    }

    [Test]
    public async Task OnlyTheNamedInstallationIsRemoved()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);
        var edge = this.OtherData("edge-2");
        await this.InstallAsync(data: edge, name: "edge-2", keySource: StoreKeySource.Systemd);

        var exitCode = await this.UninstallAsync(name: "edge-2", deleteData: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Lines).Contains("systemctl disable --now cogito-edge-2");
        await Assert.That(this.Host.Files.Keys.Order().ToArray()).IsEquivalentTo(new[] { CredentialPath, LauncherBeside, Sudoers, UnitPath });
        await Assert.That(Directory.Exists(edge)).IsFalse();
        await Assert.That(File.Exists(this.StorePath)).IsTrue();
    }

    [Test]
    public async Task ACredentialLeftWithoutItsUnitIsStillRemoved()
    {
        this.Host.Files[CredentialPath] = "sealed";

        var exitCode = await this.UninstallAsync(deleteData: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl disable", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.Host.DeletedDirectories).IsEmpty();
        await Assert.That(this.Output.ToString()).Contains("its data folder is not known");
    }

    [Test]
    public async Task WithoutRootItSaysItNeedsSudoAndRemovesNothing()
    {
        await this.InstallAsync();
        this.Host.Commands.Clear();
        this.Host.IsRoot = false;

        var exitCode = await this.UninstallAsync(deleteData: true);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs sudo");
        await Assert.That(this.Host.Commands).IsEmpty();
        await Assert.That(this.Written.Count()).IsEqualTo(4);
        await Assert.That(Directory.Exists(this.Data)).IsTrue();
    }

    [Test]
    public async Task AServiceThatWillNotStopKeepsItsUnitAndData()
    {
        await this.InstallAsync();
        this.Host.Failing = "systemctl disable";

        var exitCode = await this.UninstallAsync(deleteData: true);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Written.Count()).IsEqualTo(4);
        await Assert.That(Directory.Exists(this.Data)).IsTrue();
    }
}
