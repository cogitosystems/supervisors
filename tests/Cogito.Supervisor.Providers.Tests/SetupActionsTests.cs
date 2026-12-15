using System.Buffers.Text;
using System.Text;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Tests;

/// <summary>
/// Sealing a harness's keys to its machine in <see cref="SetupActions"/> (feature 0010 R24, ADR-0056): a held store key
/// is always sealed, the connection key only where the launcher can't carry standard input secretly, each to the install
/// key Setup's install-key makes, under an info naming the harness and the option.
/// </summary>
public sealed class SetupActionsTests
{
    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly HeldKey StoreKey = new(Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()));

    private readonly FakeBundles bundles = new();
    private readonly ListLogger logger = new();

    // Scenario: A launcher that carries secret input installs as before under cogito2 custody
    [Test]
    public async Task ALauncherThatCarriesSecretInputInstallsWithTheKeyOnStandardInput()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);

        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None);

        await Assert.That(launcher.Targets).DoesNotContain("install-key");
        var install = launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(install.Arguments).IsEquivalentTo(["install", "--bundle", "/bundles/1.2.0.tar.gz", "--key", "-", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(install.Input).IsEqualTo(FakeWork.Key);
    }

    // Scenario: A held key is sealed even where the launcher carries secret input
    [Test]
    public async Task AHeldKeyIsSealedEvenWhereTheLauncherCarriesSecretInput()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);

        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey);

        await Assert.That(launcher.Targets).IsEquivalentTo(["install-key", "install", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var install = launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(install.Arguments).Contains("--store-key-sealed");
        await Assert.That(install.Arguments.Take(5)).IsEquivalentTo(["install", "--bundle", "/bundles/1.2.0.tar.gz", "--key", "-"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(install.Input).IsEqualTo(FakeWork.Key);
        await Assert.That(launcher.Opened["--store-key-sealed"]).IsEqualTo(StoreKey.Value);
        await Assert.That(launcher.Runs.Any(run => run.Arguments.Any(argument => argument.Contains(StoreKey.Value, StringComparison.Ordinal)))).IsFalse();
    }

    // R10, R24: a launcher that would keep standard input gets the connection key sealed too
    [Test]
    public async Task ALauncherThatKeepsStandardInputGetsTheConnectionKeySealed()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false);
        var work = new FakeWork(FakeWork.Deploy(Harness));

        await this.Actions(launcher).DeployAsync(work, GatewayStatus.Nothing, CancellationToken.None, StoreKey);

        var install = launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(install.Input).IsNull();
        await Assert.That(install.Arguments).DoesNotContain("--key");
        await Assert.That(launcher.Opened["--key-sealed"]).IsEqualTo(FakeWork.Key);
        await Assert.That(launcher.Opened["--store-key-sealed"]).IsEqualTo(StoreKey.Value);
        await Assert.That(launcher.Runs.Any(run => run.Arguments.Any(argument => argument.Contains(FakeWork.Key, StringComparison.Ordinal)))).IsFalse();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // A sealed value is logged by its length, never its content
    [Test]
    public async Task ASealedValueIsLoggedByItsLengthAlone()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false);

        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey);

        var sealedValue = launcher.Given("--store-key-sealed")!;
        await Assert.That(this.logger.Lines).Contains($"Debug: Sealed --store-key-sealed for harness {Harness} to its install key: {sealedValue.Length} characters.");
        await Assert.That(this.logger.Lines.Any(line => line.Contains(sealedValue, StringComparison.Ordinal) || line.Contains(StoreKey.Value, StringComparison.Ordinal))).IsFalse();
    }

    // A gateway uninstalled with its data kept is installed with its connection: the store key alone is sealed
    [Test]
    public async Task AConnectedHarnessIsInstalledWithTheStoreKeyAlone()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false);
        var work = new FakeWork(FakeWork.Deploy(Harness));

        await this.Actions(launcher).DeployAsync(work, new GatewayStatus(null, null, true, false), CancellationToken.None, StoreKey);

        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(launcher.Opened.Keys).IsEquivalentTo(["--store-key-sealed"]);
    }

    // An upgrade keeps the key installed: nothing is sealed
    [Test]
    public async Task AnUpgradeSealsNothing()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false);

        await this.Actions(launcher).DeployAsync(
            new FakeWork(FakeWork.Deploy(Harness, "1.3.0")), new GatewayStatus("1.2.0", "systemd", true, true), CancellationToken.None, StoreKey);

        await Assert.That(launcher.Targets).DoesNotContain("install-key");
        await Assert.That(launcher.Runs.Single(run => run.Arguments[0] == "upgrade").Arguments).DoesNotContain("--store-key-sealed");
    }

    [Test]
    [Arguments(null, false, false, true)]
    [Arguments(null, true, false, true)]
    [Arguments("1.2.0", true, true, false)]
    [Arguments("1.1.0", true, true, false)]
    public async Task OnlyAnInstallNeedsAHeldKey(string? installed, bool connected, bool active, bool installs)
    {
        await Assert.That(SetupActions.Installs(new GatewayStatus(installed, null, connected, active), "1.2.0")).IsEqualTo(installs);
    }

    // Scenario: A Setup without install-key
    [Test]
    public async Task ASetupWithoutInstallKeyFailsSayingItPredatesTheContract()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false) { KnowsInstallKey = false };
        var work = new FakeWork(FakeWork.Deploy(Harness));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Actions(launcher).DeployAsync(work, GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failed!.Message).Contains("echo 1.2.0's Setup predates launcher contract 2.4 and can't take a sealed key, which this harness needs: make a newer release current.");
        await Assert.That(launcher.Targets).DoesNotContain("install");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.bundles.Deleted).IsEquivalentTo(["/bundles/1.2.0.tar.gz"]);
    }

    // Scenario: A public key that isn't a P-256 point
    [Test]
    [Arguments("AAAA")]
    [Arguments("not base64url!")]
    public async Task APublicKeyThatIsNotAPointFailsNamingTheRelease(string publicKey)
    {
        var launcher = new FakeLauncher(carriesSecretInput: true) { PublicKey = publicKey };

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey));

        await Assert.That(failed!.Message).Contains("answered no P-256 public key");
        await Assert.That(failed.Message).Contains("echo 1.2.0's Setup");
        await Assert.That(launcher.Targets).DoesNotContain("install");
    }

    // Scenario: A sealed value opens only for its harness and its purpose
    [Test]
    public async Task ASealedValueOpensOnlyForItsHarnessAndItsPurpose()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey);
        var sealedValue = Base64Url.DecodeFromChars(launcher.Given("--store-key-sealed")!);

        var opened = Hpke.Open(launcher.InstallKey!, Encoding.UTF8.GetBytes($"cogito-gateway:store:{Harness}"), [], sealedValue);

        await Assert.That(Encoding.UTF8.GetString(opened)).IsEqualTo(StoreKey.Value);
        await Assert.That(() => Hpke.Open(launcher.InstallKey!, Encoding.UTF8.GetBytes($"cogito-gateway:connection:{Harness}"), [], sealedValue))
            .Throws<System.Security.Cryptography.CryptographicException>();
        await Assert.That(() => Hpke.Open(launcher.InstallKey!, Encoding.UTF8.GetBytes($"cogito-gateway:store:{Guid.NewGuid():N}"), [], sealedValue))
            .Throws<System.Security.Cryptography.CryptographicException>();
    }

    // #44: a failure says Setup's last line; the log keeps all it wrote, where the cause usually is
    [Test]
    public async Task AFailedTargetLogsAllThatSetupWrote()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["install"] = new LauncherResult(1, "Unpacking the bundle.\ntar: gateway/lib/libicu.so: No space left on device\nerror: install failed.\n");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failed!.Message).Contains("exited with code 1: error: install failed.");
        await Assert.That(failed.Message).DoesNotContain("No space left on device");
        await Assert.That(this.logger.Lines).Contains(
            $"Warning: Setup's install for harness {Harness} exited with code 1. It wrote:\nUnpacking the bundle.\ntar: gateway/lib/libicu.so: No space left on device\nerror: install failed.");
    }

    // #44: a machine target names no harness
    [Test]
    public async Task AFailedMachineTargetLogsAllThatSetupWrote()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["machine-update"] = new LauncherResult(1, "E: Could not get lock /var/lib/dpkg/lock-frontend.\nerror: the update failed.");

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Actions(launcher).RunMachineAsync("machine-update", [], SetupActions.UpdateTimeout, CancellationToken.None));

        await Assert.That(this.logger.Lines).Contains(
            "Warning: Setup's machine-update exited with code 1. It wrote:\nE: Could not get lock /var/lib/dpkg/lock-frontend.\nerror: the update failed.");
    }

    // #44: a target that wrote nothing says so
    [Test]
    public async Task AFailedTargetThatWroteNothingSaysSo()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["start"] = new LauncherResult(1, string.Empty);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Actions(launcher).RunAsync(Harness, "start", [], null, SetupActions.ReadTimeout, CancellationToken.None));

        await Assert.That(this.logger.Lines).Contains($"Warning: Setup's start for harness {Harness} exited with code 1. It wrote:\n(nothing)");
    }

    // Feature 0073 R5: A deploy reports Setup's install with its limit
    [Test]
    public async Task ADeployReportsSetupsInstallWithItsLimit()
    {
        var work = new FakeWork(FakeWork.Deploy(Harness));

        await this.Actions(new FakeLauncher(carriesSecretInput: true)).DeployAsync(work, GatewayStatus.Nothing, CancellationToken.None);

        await Assert.That(work.Reports.Select(report => report.Message).ToList()).IsEquivalentTo(
            [(string?)"Downloading 1.2.0.", "Installing 1.2.0; waiting up to 15 minutes for Setup.", "The gateway is started at version 1.2.0."],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Feature 0073 R5: An upgrade reports Setup's upgrade with its limit
    [Test]
    public async Task AnUpgradeReportsSetupsUpgradeWithItsLimit()
    {
        var work = new FakeWork(FakeWork.Deploy(Harness));
        var launcher = new FakeLauncher(carriesSecretInput: true);

        await this.Actions(launcher).UpdateAsync(work, new GatewayStatus("1.1.0", "systemd", true, true), CancellationToken.None);

        await Assert.That(launcher.Targets).Contains("upgrade");
        await Assert.That(work.Reports.Select(report => report.Message)).Contains("Upgrading to 1.2.0; waiting up to 15 minutes for Setup.");
    }

    private SetupActions Actions(FakeLauncher launcher) => new(launcher, this.bundles, this.logger, "sudo refused it");
}
