using Cogito.Supervisor.Providers.Local.Installation;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>
/// What <c>install</c> and <c>uninstall</c> add for the provider <c>local</c> (feature 0171, R9; ADR-0341; feature 0040,
/// R7 and R8, ADR-0061), against a fake machine: the archive's launcher placed every time, the one sudoers rule naming it
/// checked with <c>visudo -cf</c>, a unit that may reach root through them, and their removal. What sudo and systemd
/// really do with them is the manual procedure's.
/// </summary>
public sealed class LocalInstallTests : InstallerTestBase
{
    private const UnixFileMode Executable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    [Test]
    public async Task ItPlacesTheLauncherAndTheSudoersRuleAndALocalUnit()
    {
        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("the launcher, 0.2.0");
        await Assert.That(this.Host.Modes[Launcher]).IsEqualTo(Executable);
        await Assert.That(this.Host.Files[Sudoers]).IsEqualTo("cogito-supervisor ALL=(root) NOPASSWD: /usr/local/sbin/cogito-launcher\n");
        await Assert.That(this.Host.Modes[Sudoers]).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.GroupRead);
        await Assert.That(this.Host.Files.Keys.Any(path => path.EndsWith(".new", StringComparison.Ordinal))).IsFalse();

        // each written under another name, made root's and checked, then renamed
        await Assert.That(this.Host.Lines).Contains($"chown root:root {Launcher}.new");
        await Assert.That(this.Host.Lines).Contains($"visudo -cf {Sudoers}.new");
        await Assert.That(this.Host.Lines).Contains($"chown root:root {Sudoers}.new");

        var unit = this.Host.Files[UnitPath];
        await Assert.That(unit).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data {this.Data} --key-source systemd --key-protection hardware\n");
        await Assert.That(unit).DoesNotContain("--provider");
        await Assert.That(unit).DoesNotContain("NoNewPrivileges");
        await Assert.That(unit).DoesNotContain("ProtectSystem");
        await Assert.That(unit).Contains("ProtectHome=yes\n");
        await Assert.That(unit).Contains("PrivateTmp=yes\n");
        await Assert.That(this.Output.ToString()).Contains($"may run {Launcher} as root, and nothing else");
    }

    // #169: the check runs before the service starts, and now after the launcher and the rule, which its setup line runs.
    [Test]
    public async Task TheCheckRunsAfterTheRuleAndBeforeTheServiceStarts()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);

        var lines = this.Host.Lines.ToList();
        var rule = lines.IndexOf($"visudo -cf {Sudoers}.new");
        var check = lines.FindIndex(line => line.StartsWith("systemd-run ", StringComparison.Ordinal));
        var start = lines.IndexOf("systemctl enable --now cogito-supervisor");

        await Assert.That(rule).IsLessThan(check);
        await Assert.That(check).IsLessThan(start);
        await Assert.That(lines[check]).EndsWith("check --data " + this.Data + " --key-source systemd --key-protection hardware");
    }

    // Feature 0025, Scenario: A weak host's preflight at install: the launcher and the rule as for any local supervisor,
    // and its check run as its user with its own key source; Feature 0030: and with its sealed identity, as its unit loads it.
    [Test]
    public async Task AWeakHostHasTheLauncherAndTheRuleAndItsCheckLoadsItsSealedIdentity()
    {
        var exitCode = await this.InstallAsync(key: ConnectionKey(Guid.NewGuid().ToString("N")));

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("the launcher, 0.2.0");
        await Assert.That(this.Host.Files[Sudoers]).IsEqualTo("cogito-supervisor ALL=(root) NOPASSWD: /usr/local/sbin/cogito-launcher\n");

        var lines = this.Host.Lines.ToList();
        var rule = lines.IndexOf($"visudo -cf {Sudoers}.new");
        var check = lines.FindIndex(line => line.StartsWith("systemd-run ", StringComparison.Ordinal));
        await Assert.That(rule).IsLessThan(check);
        await Assert.That(lines[check]).IsEqualTo(
            $"systemd-run --quiet --pipe --wait --collect --uid=cogito-supervisor --gid=cogito-supervisor --property=LoadCredentialEncrypted=identity:{IdentityPath} -- /opt/cogito/supervisor/cogito-supervisor check --data {this.Data} --key-source cogito2");
        await Assert.That(lines[check]).DoesNotContain("store-key");
    }

    // #7, R4: where bundles come from is the assignment's to say, so install takes no --releases.
    [Test]
    public async Task TheReleasesOptionIsNotOneInstallTakes()
    {
        var exitCode = await InstallCommand.RunAsync(["install", "--data", this.Data, "--releases", "https://example.com"], this.Host, this.Output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("install does not take '--releases'.");
        await this.WroteNothingAsync();
    }

    // Feature 0040, Scenario: reinstalling replaces the launcher
    [Test]
    public async Task ALauncherPlacedByAnOlderSupervisorIsReplaced()
    {
        this.Host.Files[Launcher] = "the launcher, 0.1.9, placed by an older supervisor";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("the launcher, 0.2.0");
        await Assert.That(this.Host.Modes[Launcher]).IsEqualTo(Executable);
        await Assert.That(this.Host.Lines).Contains($"chown root:root {Launcher}.new");
        await Assert.That(this.Output.ToString()).Contains($"Placed {Launcher}, the launcher this archive carries.");
    }

    // #3, D3: a variant has one provider, so install refuses --provider as it refuses any argument it does not know.
    [Test]
    public async Task TheProviderOptionIsNotOneInstallTakes()
    {
        var exitCode = await InstallCommand.RunAsync(["install", "--provider", "local", "--data", this.Data], this.Host, this.Output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("install does not take '--provider'.");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task WithoutSudoItIsRefusedAndWritesNothing()
    {
        this.Host.HasSudo = false;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs sudo and visudo");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task WithoutSudoersDotDItIsRefusedAndWritesNothing()
    {
        this.Host.Directories.Remove("/etc/sudoers.d");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("/etc/sudoers.d");
        await this.WroteNothingAsync();
    }

    // Feature 0040, Scenario: an archive without the launcher, even where one is placed already
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnArchiveWithoutTheLauncherIsRefusedAndWritesNothing(bool placed)
    {
        this.Host.Files.Remove(LauncherBeside);
        if (placed)
        {
            this.Host.Files[Launcher] = "the launcher, 0.1.9";
        }

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            $"This archive carries no launcher ({LauncherBeside}), so it can't place one. Install an official archive from downloads.cogito2.ai, which carries cogito-launcher beside cogito-supervisor.");
        await Assert.That(this.Written.Where(path => path != Launcher)).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    // Feature 0040, Scenario: install over local 0.1.x
    [Test]
    public async Task AMachineSetUpByLocal01xIsRefusedNamingItsHarnessesAndTheStepsAndNothingIsChanged()
    {
        var first = "6f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f";
        var second = "5f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f";
        this.Host.Files[$"/etc/cogito/gateway/{first}/setup.json"] = """{ "version": "0.7.0" }""";
        this.Host.Files[$"/etc/cogito/gateway/{second}/setup.json"] = """{ "version": "0.7.0" }""";
        this.Host.Files["/usr/local/sbin/cogito-gateway-setup"] = "a gateway's Setup";
        var before = this.Host.Files.Keys.ToList();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        var said = this.Output.ToString().TrimEnd();
        await Assert.That(said).StartsWith($"This machine was set up by local 0.1.x: harnesses {second}, {first} were installed through a gateway's Setup as the launcher");
        await Assert.That(said).Contains("remove each harness from this machine in the web app, without keeping its data");
        await Assert.That(said).Contains("uninstall the old supervisor ('sudo ./supervisor.sh uninstall' from its folder), then install this one again. Nothing was changed.");
        await Assert.That(this.Host.Files.Keys).IsEquivalentTo(before);
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("systemd-creds encrypt", StringComparison.Ordinal))).IsFalse();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

    // Feature 0040, R7: a gateway installed through this launcher, whose record says so, is no 0.1.x machine
    [Test]
    public async Task AMachineWhoseGatewaysThisLauncherRanInstalls()
    {
        this.Host.Files[$"/etc/cogito/gateway/{Guid.NewGuid():N}/setup.json"] = """{ "version": "1.0.0" }""";
        this.Host.Files[LauncherRecord] = """{"version":"1.0.0"}""";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("the launcher, 0.2.0");
    }

    [Test]
    public async Task ARuleVisudoRefusesIsRemovedAndTheServiceIsNotStarted()
    {
        this.Host.VisudoExitCode = 1;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Output.ToString()).Contains("visudo refused the sudoers rule");
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey($"{Sudoers}.new")).IsFalse();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task TheGatewayOptionIsNotOneInstallTakes()
    {
        var exitCode = await InstallCommand.RunAsync(["install", "--data", this.Data, "--gateway", "/opt/cogito/gateway-build"], this.Host, this.Output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("install does not take '--gateway'.");
        await this.WroteNothingAsync();
    }

    // #20, R7: Setup keeps a state per harness's gateway (launcher contract 2.0); any one of them keeps the launcher.
    [Test]
    public async Task UninstallWithAGatewayInstalledRemovesTheRuleAndKeepsTheLauncherAndTheGateway()
    {
        var state = $"/etc/cogito/gateway/{Guid.NewGuid():N}/setup.json";
        await this.InstallAsync();
        this.Host.Files[state] = """{ "version": "1.2.0", "key_source": "cogito2" }""";
        this.Host.Commands.Clear();

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(Launcher)).IsTrue();
        await Assert.That(this.Host.Files.ContainsKey(state)).IsTrue();
        await Assert.That(this.Host.Lines.Any(line => line.Contains("cogito-gateway", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.Host.DeletedDirectories).IsEmpty();
        await Assert.That(this.Output.ToString()).Contains($"A gateway is installed here, so {Launcher}, /var/lib/cogito/launcher and the gateway are kept.");
    }

    // #20, R7: launcher 1.0's one state, and Setup's own records beside the gateways' folders, are no gateway installed.
    [Test]
    [Arguments("/etc/cogito/gateway/setup.json")]
    [Arguments("/etc/cogito/gateway/launcher.json")]
    public async Task UninstallWithNoGatewaysStateRemovesTheLauncher(string file)
    {
        await this.InstallAsync();
        this.Host.Files[file] = "{}";

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(Launcher)).IsFalse();
        await Assert.That(this.Output.ToString()).Contains($"Removed {Sudoers}, {Launcher} and /var/lib/cogito/launcher.");
    }

    // Feature 0040, R8: the launcher and what it keeps go with the last supervisor's rule; a gateway's Setup is Setup's
    [Test]
    public async Task UninstallWithNoGatewayRemovesTheRuleTheLauncherAndWhatItKeepsAndNeverAGatewaysSetup()
    {
        await this.InstallAsync();
        this.Host.Directories.Add("/var/lib/cogito/launcher");
        this.Host.Files["/usr/local/sbin/cogito-gateway-setup"] = "a gateway's Setup";

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(Launcher)).IsFalse();
        await Assert.That(this.Host.DeletedDirectories).IsEquivalentTo(["/var/lib/cogito/launcher"]);
        await Assert.That(this.Host.Files.ContainsKey("/usr/local/sbin/cogito-gateway-setup")).IsTrue();
        await Assert.That(this.Output.ToString()).Contains($"Removed {Sudoers}, {Launcher} and /var/lib/cogito/launcher.");
    }

    /// <summary>Nothing but what the test put there: no rule, launcher, credential or unit, and no service.</summary>
    private async Task WroteNothingAsync()
    {
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }
}
