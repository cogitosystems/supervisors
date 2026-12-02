using Cogito.Supervisor.Host.Installation;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// What <c>install</c> and <c>uninstall</c> add for the provider <c>local</c> (feature 0171, R9; ADR-0340, ADR-0341),
/// against a fake machine: the launcher placed from the archive's Setup when there is none, the one sudoers rule checked
/// with <c>visudo -cf</c>, a unit that may reach root through them, and their removal. What sudo and systemd really do
/// with them is the manual procedure's.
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
        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("setup, 1.2.0");
        await Assert.That(this.Host.Modes[Launcher]).IsEqualTo(Executable);
        await Assert.That(this.Host.Files[Sudoers]).IsEqualTo("cogito-supervisor ALL=(root) NOPASSWD: /usr/local/sbin/cogito-gateway-setup\n");
        await Assert.That(this.Host.Modes[Sudoers]).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.GroupRead);
        await Assert.That(this.Host.Files.Keys.Any(path => path.EndsWith(".new", StringComparison.Ordinal))).IsFalse();

        // each written under another name, made root's and checked, then renamed
        await Assert.That(this.Host.Lines).Contains($"chown root:root {Launcher}.new");
        await Assert.That(this.Host.Lines).Contains($"visudo -cf {Sudoers}.new");
        await Assert.That(this.Host.Lines).Contains($"chown root:root {Sudoers}.new");

        var unit = this.Host.Files[UnitPath];
        await Assert.That(unit).Contains($"--key-source systemd --provider local\n");
        await Assert.That(unit).DoesNotContain("NoNewPrivileges");
        await Assert.That(unit).DoesNotContain("ProtectSystem");
        await Assert.That(unit).Contains("ProtectHome=yes\n");
        await Assert.That(unit).Contains("PrivateTmp=yes\n");
        await Assert.That(this.Output.ToString()).Contains($"may run {Launcher} as root, and nothing else");
    }

    // #169: the check runs before the service starts, and now after the launcher and the rule, which its setup line runs.
    [Test]
    public async Task TheCheckRunsWithTheProviderAfterTheRuleAndBeforeTheServiceStarts()
    {
        await this.InstallAsync(provider: "local", releases: "https://releases.cogito2.test/releases");

        var lines = this.Host.Lines.ToList();
        var rule = lines.IndexOf($"visudo -cf {Sudoers}.new");
        var check = lines.FindIndex(line => line.StartsWith("systemd-run ", StringComparison.Ordinal));
        var start = lines.IndexOf("systemctl enable --now cogito-supervisor");

        await Assert.That(rule).IsLessThan(check);
        await Assert.That(check).IsLessThan(start);
        await Assert.That(lines[check]).EndsWith("check --data " + this.Data + " --key-source systemd --provider local --releases https://releases.cogito2.test/releases");
        await Assert.That(this.Host.Files[UnitPath]).Contains("--provider local --releases https://releases.cogito2.test/releases\n");
    }

    [Test]
    public async Task ALauncherAlreadyThereIsKept()
    {
        this.Host.Files[Launcher] = "setup, 1.3.0, placed by an installed gateway";

        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Launcher]).IsEqualTo("setup, 1.3.0, placed by an installed gateway");
        await Assert.That(this.Host.Lines.Any(line => line.Contains($"{Launcher}.new", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsTrue();
    }

    [Test]
    public async Task LocalIsTheDefault()
    {
        var options = InstallCommand.ParseInstall(["--data", "/var/lib/cogito/supervisor", "--key", "k"]);

        await Assert.That(options.Provider).IsEqualTo("local");
    }

    [Test]
    public async Task WithoutSudoItIsRefusedAndWritesNothing()
    {
        this.Host.HasSudo = false;

        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs sudo and visudo");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task WithoutSudoersDotDItIsRefusedAndWritesNothing()
    {
        this.Host.Directories.Remove("/etc/sudoers.d");

        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("/etc/sudoers.d");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task WithoutTheArchivesSetupItIsRefusedAndWritesNothing()
    {
        this.Host.Files.Remove(Setup);

        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains(Setup);
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task ARuleVisudoRefusesIsRemovedAndTheServiceIsNotStarted()
    {
        this.Host.VisudoExitCode = 1;

        var exitCode = await this.InstallAsync(provider: "local");

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Output.ToString()).Contains("visudo refused the sudoers rule");
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey($"{Sudoers}.new")).IsFalse();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("process")]
    [Arguments("cloud")]
    public async Task AProviderThereIsNotIsRefused(string provider)
    {
        var exitCode = await this.InstallAsync(provider: provider, releases: "/srv/bundles");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains($"There is no provider '{provider}': the providers are local.");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task TheGatewayOptionIsNotOneInstallTakes()
    {
        var exitCode = await InstallCommand.RunAsync(["install", "--data", this.Data, "--gateway", "/opt/cogito/gateway-build"], this.Host, this.Output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("install does not take '--gateway'.");
        await this.WroteNothingAsync();
    }

    [Test]
    public async Task UninstallWithAGatewayInstalledRemovesTheRuleAndKeepsTheLauncherAndTheGateway()
    {
        await this.InstallAsync(provider: "local");
        this.Host.Files["/etc/cogito/gateway/setup.json"] = """{ "version": "1.2.0", "key_source": "cogito2" }""";
        this.Host.Commands.Clear();

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(Launcher)).IsTrue();
        await Assert.That(this.Host.Files.ContainsKey("/etc/cogito/gateway/setup.json")).IsTrue();
        await Assert.That(this.Host.Lines.Any(line => line.Contains("cogito-gateway", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task UninstallWithNoGatewayRemovesTheRuleAndTheLauncher()
    {
        await this.InstallAsync(provider: "local");

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(Sudoers)).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(Launcher)).IsFalse();
        await Assert.That(this.Output.ToString()).Contains($"Removed {Sudoers} and {Launcher}.");
    }

    /// <summary>Nothing but what the test put there: no rule, launcher, credential or unit, and no service.</summary>
    private async Task WroteNothingAsync()
    {
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }
}
