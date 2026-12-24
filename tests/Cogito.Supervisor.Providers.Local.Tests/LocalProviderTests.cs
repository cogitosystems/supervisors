using System.Text.Json;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Work;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary>
/// The <c>local</c> provider (feature 0171, R5 to R7) over a fake launcher, which keeps a gateway per harness as Setup's
/// <c>status --harness</c> reports it and changes it as each target would, and a fake download host: every row of R5's
/// table, that the connection key is fetched only for a gateway that is not connected and goes to the launcher's standard
/// input alone, its preflight; that it deploys the assignment's bundle, deleted once used (#7, R1 to R3); and that it acts
/// on the assignment's harness's gateway alone, one action at a time (#20, R3 to R6); and that an action leaving a
/// harness started reads its status again and reports its runtime and sandbox, which fail nothing (#27, ADR-0041); and
/// that its one machine is its catalogue's environment, read with <c>machine-status</c> and no harness, never beside an
/// action (#29, R4, ADR-0043); and that it carries out its machine's work with Setup's machine targets under the same
/// one-at-a-time, a reboot remembered so that the same work, once the machine is back, doesn't reboot it again (#29, R8,
/// R10, R11, ADR-0044).
/// </summary>
public sealed partial class LocalProviderTests : IDisposable
{
    private const string Rid = "linux-x64";

    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly string Other = Guid.NewGuid().ToString("N");

    private readonly string data = Path.Combine(Path.GetTempPath(), "cogito-local-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLauncher launcher;
    private readonly FakeDownloads downloads = new();
    private readonly ListLogger logger = new();

    public LocalProviderTests()
    {
        Directory.CreateDirectory(this.data);
        this.launcher = new FakeLauncher(Path.Combine(this.data, "cogito-launcher"));
    }

    public void Dispose()
    {
        if (Directory.Exists(this.data))
        {
            Directory.Delete(this.data, recursive: true);
        }
    }

    // #7, R1: of the release's bundles for linux-x64 and linux-arm64, a linux-x64 machine downloads its own, and Setup is
    // run with that file.
    [Test]
    public async Task AFirstDeployDownloadsTheAssignmentsBundleAndInstallsItWithTheKeyOnStandardInput()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        var install = this.launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.2.0", Rid)]);
        await Assert.That(this.launcher.Given).IsEquivalentTo([$"echo-1.2.0-{Rid}.tar.gz"]);
        await Assert.That(work.KeysAsked).IsEqualTo(1);
        await Assert.That(install.Arguments).IsEquivalentTo(
            ["install", "--bundle", this.Downloaded("1.2.0"), "--key", "-", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(install.Input).IsEqualTo(FakeReporter.Key);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0.");
        await Assert.That(work.Reports.Select(report => report.Message)).Contains("Downloading 1.2.0.");
        await Assert.That(work.Reports.Select(report => report.Message)).Contains("Installing 1.2.0; waiting up to 15 minutes for Setup.");

        // the bundle is not kept once installed, and the key is in no argument, file or log line
        await Assert.That(File.Exists(this.Downloaded("1.2.0"))).IsFalse();
        await Assert.That(this.launcher.Runs.SelectMany(run => run.Arguments).Any(argument => argument.Contains(FakeReporter.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeReporter.Key, StringComparison.Ordinal))).IsFalse();
        foreach (var file in Directory.EnumerateFiles(this.data, "*", SearchOption.AllDirectories))
        {
            await Assert.That(File.ReadAllText(file)).DoesNotContain(FakeReporter.Key);
        }
    }

    // #20, R3: every target names the assignment's harness, status first.
    [Test]
    public async Task EveryTargetButCheckNamesTheAssignmentsHarness()
    {
        await this.Provider().DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.launcher.Runs[0].Arguments).IsEquivalentTo(["status", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        foreach (var run in this.launcher.Runs)
        {
            await Assert.That(run.Arguments.TakeLast(2)).IsEquivalentTo(["--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ADeployOfWhatIsThereReportsStartedAndDoesNothingElse()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "status"]);
        await Assert.That(this.downloads.Requested).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    // #20, R4: a harness removed keeping its data, then deployed again, finds its connection and needs no new key.
    [Test]
    public async Task ARedeployOverItsOwnKeptDataNeedsNoKey()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus(null, null, true, false);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.3.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo(
            ["install", "--bundle", this.Downloaded("1.3.0"), "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Input).IsNull();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task ADeployOfAnotherVersionOverItsOwnInstallationUpgradesWithNoKey()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.3.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "upgrade", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.launcher.Gateway(Harness).Installed).IsEqualTo("1.3.0");
    }

    // #20, R4: another harness's gateway, running or only its kept data, is never purged to make room (decision 6 is gone).
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ADeployBesideAnotherHarnessLeavesItAlone(bool running)
    {
        var other = running ? new GatewayStatus("1.2.0", "cogito2", true, true) : new GatewayStatus(null, null, true, false);
        this.launcher.Gateways[Other] = other;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Arguments).Contains("--key");
        await Assert.That(work.KeysAsked).IsEqualTo(1);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.launcher.Named(Other)).IsEmpty();
        await Assert.That(this.launcher.Gateway(Other)).IsEqualTo(other);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal))).IsFalse();
    }

    // The bundle is fetched before anything changes: a version this machine cannot have leaves the harness as it was.
    [Test]
    public async Task ABundleThatIsMissingLeavesItsKeptDataAlone()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus(null, null, true, false);
        this.downloads.Missing = true;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(this.launcher.Gateway(Harness).Connected).IsTrue();
    }

    [Test]
    public async Task ADeployOfADisabledHarnessInstallsItThenStopsIt()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0", run: "stopped"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        // Scenario: A stopped harness is not read again
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is installed at version 1.2.0, and stopped.");
        await Assert.That(this.launcher.Gateway(Harness).Active).IsFalse();
    }

    [Test]
    public async Task AnUpdateDownloadsTheVersionUpgradesAndStarts()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Update, version: "1.3.0"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.3.0", Rid)]);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "upgrade", "start", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo(
            ["upgrade", "--bundle", this.Downloaded("1.3.0"), "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(File.Exists(this.Downloaded("1.3.0"))).IsFalse();

        // #20: the other harness stays at its version
        await Assert.That(this.launcher.Gateway(Other).Installed).IsEqualTo("1.2.0");
    }

    [Test]
    public async Task AnUpdateOfAStoppedHarnessLeavesItStopped()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeReporter(Assignment(WorkAssignment.Update, version: "1.2.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.downloads.Requested).IsEmpty();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    [Arguments(WorkAssignment.Deploy)]
    [Arguments(WorkAssignment.Update)]
    public async Task WithNoVersionCurrentItFails(string action)
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(action, version: null));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.ActAsync(work));

        await Assert.That(failure!.Message).Contains("No version is current");
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    // #7, R2: the address answers 404.
    [Test]
    public async Task ABundleTheDownloadHostDoesNotHaveFailsNamingItsAddressAndTheStatus()
    {
        this.downloads.Missing = true;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains(EchoRelease.Address("1.2.0", Rid));
        await Assert.That(failure.Message).Contains("404");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R2: a download whose SHA-256 is not the assignment's is never given to Setup.
    [Test]
    public async Task ABundleWhoseSha256DiffersIsRefusedBeforeSetupRuns()
    {
        this.downloads.Replaced = [0x1f, 0x8b, 6, 6, 6];
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains(EchoRelease.Sha256(EchoRelease.Address("1.2.0", Rid)));
        await Assert.That(failure.Message).Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([0x1f, 0x8b, 6, 6, 6])));
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R2: the assignment has no bundle for this machine.
    [Test]
    public async Task AReleaseWithNoBundleForThisMachineFailsNamingItAndDownloadsNothing()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0") with { Bundles = EchoRelease.Bundles("1.2.0", "linux-arm64", "win-x64") });

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo($"echo 1.2.0 has no bundle for {Rid}.");
        await Assert.That(this.downloads.Requested).IsEmpty();
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    // #20: Setup's refusal fails this harness's work, naming it, and acts on no other.
    [Test]
    public async Task SetupRefusingTheBundleFailsWithItsLastLineNamingTheHarness()
    {
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Failing["install"] = new LauncherResult(2, "ok: Linux\nerror: The bundle's signature is not one of the keys this Setup holds.");
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains(
            $"Setup's install for harness {Harness} exited with code 2: error: The bundle's signature is not one of the keys this Setup holds.");
        await Assert.That(failure.Message).Contains("Setup refused it");
        await Assert.That(this.launcher.Named(Other)).IsEmpty();

        // #7, R3: the refused download is not kept, so that the next attempt fetches it afresh
        await Assert.That(this.launcher.Runs.Single(run => run.Arguments[0] == "install").Arguments[2]).IsEqualTo(this.Downloaded("1.2.0"));
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R3: once Setup has installed from it, the bundle is deleted, and so is what an earlier version left.
    [Test]
    public async Task OnceInstalledTheBundlesFolderIsEmpty()
    {
        Directory.CreateDirectory(Path.Combine(this.data, "bundles"));
        await File.WriteAllBytesAsync(Path.Combine(this.data, "bundles", $"gateway-1.1.0-{Rid}.tar.gz"), [9, 9, 9]);

        await this.Provider().DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.launcher.Gateway(Harness).Installed).IsEqualTo("1.2.0");
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R3: version 1.2.0 deployed, then a restart that reinstalls it downloads it again.
    [Test]
    public async Task ARedeployDownloadsTheBundleAgain()
    {
        var provider = this.Provider();
        await provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        this.launcher.Gateways[Harness] = this.launcher.Gateway(Harness) with { Installed = null, Active = false };

        await provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.2.0", Rid), EchoRelease.Address("1.2.0", Rid)]);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status", "status", "install", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    [Test]
    [Arguments(1, "sudo: a password is required")]
    [Arguments(LauncherResult.NotFound, "sudo: No such file or directory")]
    public async Task SudoRefusingTheLauncherFailsSayingToReinstall(int exitCode, string said)
    {
        this.launcher.Failing["status"] = new LauncherResult(exitCode, said);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("reinstall the supervisor, which writes its sudoers rule");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
    }

    // #20, R3: a service target acts on the assignment's harness's gateway, and no other's.
    [Test]
    [Arguments(WorkAssignment.Stop, "stop", WorkPhases.Stopped)]
    [Arguments(WorkAssignment.Start, "start", WorkPhases.Started)]
    [Arguments(WorkAssignment.Restart, "restart", WorkPhases.Started)]
    public async Task StopStartAndRestartRunTheirTargetForTheHarness(string action, string target, string phase)
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(action, version: "1.2.0", run: action == WorkAssignment.Stop ? "stopped" : "running"));

        await this.ActAsync(work);

        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo([target, "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        string[] read = phase == WorkPhases.Started ? ["status", target, "status"] : ["status", target];
        await Assert.That(this.launcher.Targets).IsEquivalentTo(read, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(phase);
        await Assert.That(this.launcher.Gateway(Other).Active).IsTrue();
    }

    [Test]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Stop)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Update)]
    public async Task AnActionForAHarnessWithNoGatewayFailsSayingSo(string action)
    {
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(action, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.ActAsync(work));

        await Assert.That(failure!.Message).Contains($"This machine holds no gateway for harness {Harness}: it holds nothing of it.");
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    // #20, R5: a removal honours KeepData for its harness alone.
    [Test]
    [Arguments(true, "uninstall")]
    [Arguments(false, "purge")]
    public async Task ARemovalUninstallsOrPurgesTheHarnessAlone(bool keepData, string target)
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Remove, keepData: keepData, run: "absent"));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo([target, "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", target], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(this.launcher.Gateway(Harness).Connected).IsEqualTo(keepData);
        await Assert.That(this.launcher.Gateway(Other)).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, true));
        if (keepData)
        {
            await Assert.That(work.Reports[^1].Message).Contains("its data is kept on this machine until the harness is deployed here again");
            await Assert.That(this.logger.Lines).Contains($"Information: Removed harness {Harness}'s gateway; its data is kept on this machine.");
        }
        else
        {
            await Assert.That(this.logger.Lines).Contains($"Information: Removed harness {Harness}'s gateway and its data.");
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ARemovalOfAHarnessThatIsNotThereRunsNothingButStatus(bool another)
    {
        if (another)
        {
            this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        }

        var work = new FakeReporter(Assignment(WorkAssignment.Remove, keepData: false, run: "absent"));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(work.Reports.Single().Message).Contains($"Nothing of harness {Harness}");
    }

    // Feature 0088 R5: a harness's logs are read through the launcher with its id and local's size
    [Test]
    public async Task AHarnesssLogsAreReadThroughTheLauncher()
    {
        var logs = await this.Provider().LatestAsync(new Machine(FakeReporter.MachineId, FakeReporter.Location), Harness, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(
            ["logs", "--harness", Harness, "--latest", "--max-bytes", "23000"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Single().Text).IsEqualTo("The store didn't open.");
        await Assert.That(logs.Missing).IsEquivalentTo(["sandbox"]);
    }

    // Feature 0088 R4, R9: a read runs beside a stuck install, which neither waits for it nor is ended by it
    [Test]
    public async Task AReadRunsBesideAStuckInstall()
    {
        var provider = this.Provider();
        this.launcher.Holding = new TaskCompletionSource();
        var deploy = provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        await this.launcher.Entered.Task;

        var logs = await provider.LatestAsync(new Machine(FakeReporter.MachineId, FakeReporter.Location), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(deploy.IsCompleted).IsFalse();
        this.launcher.Holding.SetResult();
        await deploy;
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "logs", "status"], TUnit.Assertions.Enums.CollectionOrdering.Any);
    }

    [Test]
    public async Task AMachineAtAnotherLocationIsNotRead()
    {
        var logs = await this.Provider().LatestAsync(new Machine(FakeReporter.MachineId, "0f0f0f0f0f0f4f0f8f0f0f0f0f0f0f0f"), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    // #20, R6: one action on the machine at a time, whichever harness it is for.
    [Test]
    public async Task OneActionRunsAtATimeAcrossHarnesses()
    {
        this.launcher.Gateways[Other] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var provider = this.Provider();
        this.launcher.Holding = new TaskCompletionSource();

        var deploy = provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        await this.launcher.Entered.Task;
        var stop = provider.StopAsync(new FakeReporter(Assignment(WorkAssignment.Stop, version: "1.2.0", run: "stopped", harness: Other)), CancellationToken.None);

        // a negative with no later signal (ADR-0380): a stop held back leaves nothing to observe until the install lets go
        await Task.Delay(100);

        // the stop has not even asked Setup while the install holds the machine
        await Assert.That(this.launcher.Named(Other)).IsEmpty();

        this.launcher.Holding.SetResult();
        await Task.WhenAll(deploy, stop);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status", "status", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[4].Arguments).IsEquivalentTo(["stop", "--harness", Other], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // #20, Edge: an id Setup cannot name fails before the launcher is run, naming it.
    [Test]
    [Arguments(WorkAssignment.Deploy)]
    [Arguments(WorkAssignment.Update)]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Stop)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Remove)]
    public async Task AHarnessThatIsNotAGuidFailsBeforeTheLauncherRuns(string action)
    {
        var work = new FakeReporter(Assignment(action, harness: "../etc"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.ActAsync(work));

        await Assert.That(failure!.Message).Contains("'../etc' is not a GUID");
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    // The platform may write a harness's GUID in any of its forms; Setup is always given 32 hexadecimal digits.
    [Test]
    public async Task AHarnessWrittenWithHyphensIsNamedAsThirtyTwoDigits()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Remove, harness: Guid.ParseExact(Harness, "N").ToString("D")));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(["status", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThePreflightPassesWhenSudoRunsTheCheck()
    {
        var checks = await this.Provider().PreflightAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo([LocalProvider.SetupCheck]);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(["check"]);
        await Assert.That(this.downloads.Requested).IsEmpty();
    }

    // Feature 0040, Scenario: no resident: the launcher runs, and has no Setup to check with until a harness is deployed
    [Test]
    public async Task OnAMachineWhereNoBundleHasBeenRunThePreflightPasses()
    {
        this.launcher.Failing["check"] = new LauncherResult(
            2, "cogito-launcher: no harness bundle has been run on this machine yet, so there is no Setup to run check with: deploying a harness brings one.");

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(setup.Message).IsEqualTo(
            $"sudo runs {this.launcher.Path}; no harness bundle has been run on this machine yet, so Setup's check runs once a harness is deployed.");
    }

    [Test]
    public async Task WithNoSudoersRuleSetupFailsSayingSo()
    {
        this.launcher.Failing["check"] = new LauncherResult(1, "sudo: a password is required");

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).IsEqualTo(LocalProvider.SudoRefused);
    }

    [Test]
    public async Task ACheckThatFailsCarriesItsFailingLines()
    {
        this.launcher.Failing["check"] = new LauncherResult(2, "ok: Linux\nfailed: running as root\nok: systemd 250 or later (this is 257)\nerror: check failed: 1 of this machine's requirements is not met.");

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("failed: running as root");
        await Assert.That(setup.Message).DoesNotContain("ok: Linux");
    }

    [Test]
    public async Task WithNoLauncherSetupFailsWithoutRunningSudo()
    {
        File.Delete(this.launcher.Path);

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("There is no launcher");
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    [Test]
    public async Task OnAMachineWithNoBundleSetupFails()
    {
        var setup = (await this.Provider(rid: null).PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("Linux, x64 or arm64");
    }

    // #27, Scenario: A runtime waiting for its configuration
    [Test]
    public async Task ADeployReportsARuntimeWaitingForItsConfiguration()
    {
        this.launcher.Runtime = "waiting";
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0; its runtime is waiting for its configuration.");
        await Assert.That(this.logger.Lines).Contains($"Information: Harness {Harness}: The gateway is started at version 1.2.0; its runtime is waiting for its configuration.");
    }

    // #27, Scenario: A runtime running and a sandbox ready
    [Test]
    public async Task ARestartReportsARuntimeRunningAndASandboxReady()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Runtime = "running";
        this.launcher.Sandbox = "ready";
        var work = new FakeReporter(Assignment(WorkAssignment.Restart, version: "1.2.0"));

        await this.ActAsync(work);

        await Assert.That(work.Reports.Single().Message).IsEqualTo("The gateway is started at version 1.2.0; its runtime is running, and its sandbox is ready.");
    }

    // #27, Scenario Outline: A broken part fails nothing
    [Test]
    [Arguments("failed", "ready", "its runtime failed, and its sandbox is ready")]
    [Arguments("running", "unavailable", "its runtime is running, and its sandbox is unavailable")]
    [Arguments("stopped", null, "its runtime is stopped")]
    public async Task ABrokenPartFailsNothing(string runtime, string? sandbox, string said)
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, false);
        this.launcher.Runtime = runtime;
        this.launcher.Sandbox = sandbox;
        var work = new FakeReporter(Assignment(WorkAssignment.Start, version: "1.2.0"));

        await this.ActAsync(work);

        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"The gateway is started at version 1.2.0; {said}.");
    }

    // #27, Scenarios: A version with neither; A value the supervisor doesn't know
    [Test]
    [Arguments(null, "The gateway is started at version 1.2.0.")]
    [Arguments("restarting", "The gateway is started at version 1.2.0; its runtime is restarting.")]
    public async Task ADeploySaysWhatItsStatusSays(string? runtime, string message)
    {
        this.launcher.Runtime = runtime;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1].Message).IsEqualTo(message);
    }

    [Test]
    public async Task AnUpdateReadsItsStatusAgainAndReportsIt()
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.launcher.Runtime = "waiting";
        this.launcher.Sandbox = "unavailable";
        var work = new FakeReporter(Assignment(WorkAssignment.Update, version: "1.3.0"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1].Message).IsEqualTo(
            "The gateway is started at version 1.3.0; its runtime is waiting for its configuration, and its sandbox is unavailable.");
    }

    // #27, Scenario: The second status fails
    [Test]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Deploy)]
    public async Task ASecondStatusThatFailsIsLoggedAndTheReportIsTodays(string action)
    {
        this.launcher.Gateways[Harness] = new GatewayStatus("1.2.0", "cogito2", true, action == WorkAssignment.Deploy);
        this.launcher.Runtime = "running";
        this.launcher.FailingAgain["status"] = new LauncherResult(1, "error: systemctl is not answering.");
        var work = new FakeReporter(Assignment(action, version: "1.2.0"));

        await this.ActAsync(work);

        await Assert.That(this.launcher.Targets.Count(target => target == "status")).IsEqualTo(2);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0.");
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith($"Warning: Harness {Harness}'s gateway is started, but its status could not be read again", StringComparison.Ordinal)
            && line.Contains("error: systemctl is not answering.", StringComparison.Ordinal))).IsTrue();
    }

    // launcher 2.0: 1.0's harness is gone from status, and is ignored as any field it does not know
    [Test]
    public async Task StatusIsReadSnakeCaseAndAFieldItDoesNotKnowIsIgnored()
    {
        var status = GatewayStatus.Parse(["ok: something", """{"installed":"1.2.0","key_source":"cogito2","connected":true,"harness":"abc","active":false,"later":1}"""]);

        await Assert.That(status).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, false));
        await Assert.That(GatewayStatus.Parse(["nothing to read"])).IsNull();
    }

    // Feature 0061, R9: its one machine is the supervisor's own host, which the platform never provisions, starts, stops or
    // deprovisions. Scenario: A local supervisor is told to provision its machine (the provider's half)
    [Test]
    [Arguments(MachineAssignment.Provision, "provisioned")]
    [Arguments(MachineAssignment.Start, "started by the platform")]
    [Arguments(MachineAssignment.Stop, "stopped by the platform")]
    [Arguments(MachineAssignment.Deprovision, "deprovisioned")]
    public async Task ALifecycleActionFailsAndRunsNothing(string action, string verb)
    {
        var provider = this.Provider();
        var work = new FakeMachineReporter(FakeMachineReporter.Of(action, size: "default", version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => action switch
        {
            MachineAssignment.Provision => provider.ProvisionAsync(work, CancellationToken.None),
            MachineAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            MachineAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            _ => provider.DeprovisionAsync(work, CancellationToken.None),
        });

        await Assert.That(failure!.Message).IsEqualTo($"local's machine is the supervisor's own host: it is never {verb}.");
        await Assert.That(this.launcher.Runs).IsEmpty();
        await Assert.That(work.Reports).IsEmpty();
    }

    // Scenario: A local supervisor reports its machine at start (the provider's half): the machine held at its location
    [Test]
    public async Task ItsMachineIsReadWithMachineStatusNamingNoHarness()
    {
        var status = await this.Provider().StatusAsync(Here, CancellationToken.None);

        await Assert.That(status).IsEqualTo(FakeLauncher.Ubuntu);
        await Assert.That(status!.Summary).IsEqualTo("ubuntu 24.04, 12 pending (3 security), no reboot needed");
        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(["machine-status"]);
    }

    [Test]
    public async Task AMachineHeldAtAnotherLocationIsNotRead()
    {
        var provider = this.Provider();

        await Assert.That(await provider.StatusAsync(Machine.Of(FakeReporter.MachineId, Elsewhere), CancellationToken.None)).IsNull();
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    // Scenario: An older Setup
    [Test]
    public async Task ASetupThatRefusesMachineStatusIsTooOldToReportTheMachine()
    {
        this.launcher.Failing["machine-status"] = new LauncherResult(2, "error: unknown target 'machine-status'.");

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Here, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo(
            "Setup refused machine-status (error: unknown target 'machine-status'.): a Setup before launcher contract 2.2 is too old to report the machine, and one that isn't refuses a machine with neither apt nor dnf.");
    }

    [Test]
    public async Task ARefusalBySudoSaysToReinstall()
    {
        this.launcher.Failing["machine-status"] = new LauncherResult(1, "sudo: a password is required");

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Here, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo(LocalProvider.SudoRefused);
    }

    [Test]
    [Arguments("Reading the machine.")]
    [Arguments("{not json")]
    public async Task OutputWithNoStatusLineFailsTheRead(string output)
    {
        this.launcher.Failing["machine-status"] = new LauncherResult(0, output);

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Here, CancellationToken.None));

        await Assert.That(failure!.Message).StartsWith("Setup's machine-status said nothing this supervisor can read");
    }

    // Scenario: A read never overlaps a harness action on the same machine
    [Test]
    public async Task AReadWaitsForTheActionUnderWay()
    {
        var provider = this.Provider();
        this.launcher.Holding = new TaskCompletionSource();

        var deploy = provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        await this.launcher.Entered.Task;
        var read = provider.StatusAsync(Here, CancellationToken.None);

        // a negative with no later signal (ADR-0380): a read held back leaves nothing to observe until the install lets go
        await Task.Delay(100);
        await Assert.That(this.launcher.Targets).DoesNotContain("machine-status");

        this.launcher.Holding.SetResult();
        await Task.WhenAll(deploy, read);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status", "machine-status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Scenario: Maintain (the provider's half)
    [Test]
    public async Task MaintainRunsMachineConfigureAtTheLevelNamingNoHarness()
    {
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Maintain, maintenance: "security"));

        await this.Provider().MaintainAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(
            ["machine-configure", "--maintenance", "security"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Running, (string?)"Configuring the machine's updates: security.")]);
    }

    [Test]
    [Arguments("weekly")]
    [Arguments(null)]
    public async Task ALevelSetupDoesNotTakeFailsBeforeAnythingRuns(string? level)
    {
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Maintain, maintenance: level));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().MaintainAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("is none of off, security or managed");
        await Assert.That(this.launcher.Runs).IsEmpty();
        await Assert.That(work.Reports).IsEmpty();
    }

    // Scenario: Update (the provider's half)
    [Test]
    public async Task UpdateRunsMachineUpdate()
    {
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Update));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(["machine-update"]);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Running);
    }

    // Scenario: An update below a dependency's minimum
    [Test]
    public async Task AnUpdateBelowADependencysMinimumFailsWithSetupsLine()
    {
        this.launcher.Failing["machine-update"] = new LauncherResult(2, "Upgrading.\nerror: podman 4.9.3 is below 5.0, which harness 1.4.0 needs.");
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Update));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo(
            "Setup refused machine-update (error: podman 4.9.3 is below 5.0, which harness 1.4.0 needs.): a Setup before launcher contract 2.3 is too old to update the machine, and one that isn't refuses a machine with neither apt nor dnf, and an update that would leave a dependency below its minimum.");
    }

    [Test]
    public async Task ASetupTooOldToKnowTheTargetIsSaidSo()
    {
        this.launcher.Failing["machine-configure"] = new LauncherResult(2, "error: unknown target 'machine-configure'.");
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Maintain, maintenance: "off"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().MaintainAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("a Setup before launcher contract 2.3 is too old to configure the machine's updates");
    }

    [Test]
    public async Task WorkOnAMachineHeldAtAnotherLocationFails()
    {
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Update), Elsewhere);

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo($"This supervisor's one machine is at location {FakeReporter.Location}, not {Elsewhere}: nothing was run.");
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    // Machine work never runs beside a harness action: it waits for the one under way.
    [Test]
    public async Task MachineWorkWaitsForTheActionUnderWay()
    {
        var provider = this.Provider();
        this.launcher.Holding = new TaskCompletionSource();

        var deploy = provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        await this.launcher.Entered.Task;
        var update = provider.UpdateAsync(new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Update)), CancellationToken.None);

        // a negative with no later signal (ADR-0380): work held back leaves nothing to observe until the install lets go
        await Task.Delay(100);
        await Assert.That(this.launcher.Targets).DoesNotContain("machine-update");

        this.launcher.Holding.SetResult();
        await Task.WhenAll(deploy, update);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status", "machine-update"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Scenario: A local reboot (the provider's half)
    [Test]
    public async Task ARebootReportsRebootingRunsMachineRebootAndReadsNothingAfter()
    {
        var provider = this.Provider();
        var work = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 5));

        await provider.RebootAsync(work, CancellationToken.None);

        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Rebooting, (string?)"Rebooting the machine.")]);
        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(["machine-reboot"]);
        await Assert.That(File.ReadAllText(Path.Combine(this.data, LocalProvider.RebootFile))).IsEqualTo("5\nboot-1\n");

        // the machine is going down, and the supervisor with it: it isn't read until the next start
        await Assert.That(await provider.StatusAsync(Here, CancellationToken.None)).IsNull();
        await Assert.That(this.launcher.Targets).DoesNotContain("machine-status");
    }

    // The same reboot, still live when the supervisor starts again with the machine, isn't run again.
    [Test]
    public async Task TheSameRebootOnceTheMachineIsBackIsNotRunAgain()
    {
        await this.Provider(bootId: () => "boot-1").RebootAsync(new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 5)), CancellationToken.None);

        // the machine is back, in a new boot, and the supervisor with it
        var again = new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 5));
        var provider = this.Provider(bootId: () => "boot-2");
        await provider.RebootAsync(again, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["machine-reboot"]);
        await Assert.That(again.Reports).IsEquivalentTo([(MachinePhases.Rebooting, (string?)"The machine has rebooted.")]);
        await Assert.That(await provider.StatusAsync(Here, CancellationToken.None)).IsEqualTo(FakeLauncher.Ubuntu);

        // a later reboot is another piece of work
        await provider.RebootAsync(new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 6)), CancellationToken.None);
        await Assert.That(this.launcher.Targets.Count(target => target == "machine-reboot")).IsEqualTo(2);
    }

    // A machine still in the boot the reboot was run in didn't reboot: the work, repeated, runs it again.
    [Test]
    public async Task ARebootRepeatedInTheSameBootRunsAgain()
    {
        await this.Provider().RebootAsync(new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 5)), CancellationToken.None);
        await this.Provider().RebootAsync(new FakeMachineReporter(FakeMachineReporter.Of(MachineAssignment.Reboot, epoch: 5)), CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["machine-reboot", "machine-reboot"]);
    }

    // the machine the supervisor holds at its location, and a location that isn't its
    private static readonly Machine Here = Machine.Of(FakeReporter.MachineId, FakeReporter.Location);

    private const string Elsewhere = "0d1c2b3a49584736a5b4c3d2e1f0a9b8";

    private static WorkAssignment Assignment(string action, string? version = "1.2.0", string run = "running", bool keepData = true, string? harness = null) =>
        new(
            harness ?? Harness,
            FakeReporter.MachineId,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            keepData,
            version,
            new WorkTarget(1, run),
            EchoRelease.Runtime,
            version is null ? null : EchoRelease.Bundles(version, "linux-x64", "linux-arm64"));

    /// <summary>Where the assignment's bundle of <paramref name="version"/> for this machine is downloaded to.</summary>
    private string Downloaded(string version) =>
        Path.Combine(this.data, "bundles", $"{EchoRelease.Sha256(EchoRelease.Address(version, Rid))}.tar.gz");

    /// <summary>What is in <c>&lt;data&gt;/bundles/</c>.</summary>
    private IEnumerable<string> BundlesLeft =>
        Directory.Exists(Path.Combine(this.data, "bundles")) ? Directory.EnumerateFileSystemEntries(Path.Combine(this.data, "bundles")) : [];

    private LocalProvider Provider(string? rid = Rid, string location = FakeReporter.Location, Func<string?>? bootId = null) =>
        new(
            this.launcher,
            new AssignmentBundles(this.data, new HttpClient(this.downloads), NullLogger<AssignmentBundles>.Instance, rid),
            this.logger,
            location: () => location,
            data: this.data,
            bootId: bootId ?? (() => "boot-1"));

    private Task ActAsync(FakeReporter work)
    {
        var provider = this.Provider();
        return work.Assignment.Action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            _ => provider.RemoveAsync(work, CancellationToken.None),
        };
    }

    /// <summary>
    /// The launcher over a machine holding a gateway per harness (launcher contract <c>2.1</c>): <c>status --harness</c>
    /// answers that harness's entry in <see cref="Gateways"/>, and each other target changes it as Setup would. A target
    /// in <see cref="Failing"/> answers that instead. Its path is a real file, as the preflight looks for one.
    /// </summary>
    private sealed partial class FakeLauncher : ILauncher
    {
        private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

        public FakeLauncher(string path)
        {
            this.Path = path;
            File.WriteAllText(path, "setup");
        }

        public string Path { get; }

        // what logs --latest reads
        public const string LatestLogs = """{"entries":[{"time":"2026-12-23T14:02:11Z","level":"error","log":"gateway","text":"The store didn't open.","cut":false}],"missing":["sandbox"]}""";

        /// <summary>What <c>machine-status</c> says of the machine (launcher contract <c>2.2</c>).</summary>
        public static MachineStatus Ubuntu { get; } = new(
            "ubuntu 24.04",
            12,
            3,
            false,
            DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            "security");

        /// <summary>The gateways Setup holds, by harness; a harness not here has nothing.</summary>
        public Dictionary<string, GatewayStatus> Gateways { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, LauncherResult> Failing { get; } = new(StringComparer.Ordinal);

        /// <summary>A target here answers this from its second run on, its first as Setup would.</summary>
        public Dictionary<string, LauncherResult> FailingAgain { get; } = new(StringComparer.Ordinal);

        /// <summary>What <c>status</c> says of an installed gateway's runtime (launcher contract <c>2.1</c>).</summary>
        public string? Runtime { get; set; }

        /// <summary>What <c>status</c> says of an installed gateway's sandbox (launcher contract <c>2.1</c>).</summary>
        public string? Sandbox { get; set; }

        public List<(IReadOnlyList<string> Arguments, string? Input)> Runs { get; } = [];

        public IReadOnlyList<string> Targets => [.. this.Runs.Select(run => run.Arguments[0])];

        public List<string> Given { get; } = [];

        /// <summary>When set, a target other than <c>status</c> waits for it, having said so on <see cref="Entered"/>.</summary>
        public TaskCompletionSource? Holding { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GatewayStatus Gateway(string harness) => this.Gateways.GetValueOrDefault(harness, GatewayStatus.Nothing);

        /// <summary>The runs that named <paramref name="harness"/>.</summary>
        public IReadOnlyList<IReadOnlyList<string>> Named(string harness)
        {
            lock (this.Runs)
            {
                return [.. this.Runs.Select(run => run.Arguments).Where(arguments => HarnessOf(arguments) == harness)];
            }
        }

        public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (this.Runs)
            {
                this.Runs.Add(([.. arguments], standardInput));
            }

            var target = arguments[0];
            if (target is not ("status" or "logs") && this.Holding is { } holding)
            {
                this.Entered.TrySetResult();
                await holding.Task;
            }

            if (this.Failing.TryGetValue(target, out var failing))
            {
                return failing;
            }

            if (this.FailingAgain.TryGetValue(target, out var again) && this.Targets.Count(run => run == target) > 1)
            {
                return again;
            }

            // logs --latest (launcher contract 2.8): the harness's or the machine's latest entries
            if (target == "logs")
            {
                return new LauncherResult(0, $"Reading.\n{MachineLogsLine.Encode(LatestLogs)}");
            }

            if (target == "check")
            {
                return new LauncherResult(0, "ok: Linux\nok: running as root");
            }

            // the machine's targets take no --harness
            if (target == "machine-status")
            {
                return new LauncherResult(0, $"Reading the machine.\n{JsonSerializer.Serialize(Ubuntu, Snake)}");
            }

            if (target is "machine-configure" or "machine-update" or "machine-reboot")
            {
                return new LauncherResult(0, $"{target}: done.\n{JsonSerializer.Serialize(Ubuntu, Snake)}");
            }

            // Setup refuses every other target without --harness and 32 hexadecimal digits
            if (HarnessOf(arguments) is not { } harness || !HarnessId().IsMatch(harness))
            {
                return new LauncherResult(2, "error: --harness <id> is required: the harness's id, 32 hexadecimal digits.");
            }

            var gateway = this.Gateway(harness);
            switch (target)
            {
                case "status":
                    var said = gateway.Installed is null ? gateway : gateway with { Runtime = this.Runtime, Sandbox = this.Sandbox };
                    return new LauncherResult(0, $"Staging nothing.\n{JsonSerializer.Serialize(said, GatewayStatusJsonContext.Default.GatewayStatus)}");
                case "install":
                    var installed = VersionOf(arguments[2]);
                    if (arguments.Contains("--key"))
                    {
                        this.Gateways[harness] = new GatewayStatus(installed, "cogito2", true, true);
                    }
                    else if (!gateway.Connected)
                    {
                        return new LauncherResult(2, "error: not connected: pass --key - and the harness's connection key on standard input.");
                    }
                    else
                    {
                        this.Gateways[harness] = gateway with { Installed = installed, KeySource = "cogito2", Active = true };
                    }

                    break;
                case "upgrade":
                    if (gateway.Installed is null)
                    {
                        return new LauncherResult(2, "error: not installed: there is nothing to upgrade.");
                    }

                    this.Gateways[harness] = gateway with { Installed = VersionOf(arguments[2]), Active = true };
                    break;
                case "start" or "restart":
                    this.Gateways[harness] = gateway with { Active = true };
                    break;
                case "stop":
                    this.Gateways[harness] = gateway with { Active = false };
                    break;
                case "uninstall":
                    this.Gateways[harness] = gateway with { Installed = null, KeySource = null, Active = false };
                    break;
                case "purge":
                    this.Gateways.Remove(harness);
                    break;
            }

            return new LauncherResult(0, $"{target}d (1 changed)");
        }

        private static string? HarnessOf(IReadOnlyList<string> arguments)
        {
            var at = arguments.ToList().IndexOf("--harness");
            return at >= 0 && at + 1 < arguments.Count ? arguments[at + 1] : null;
        }

        /// <summary>What Setup was given: the content of each bundle installed or upgraded from, read as it ran.</summary>
        private string VersionOf(string bundle)
        {
            var given = File.ReadAllText(bundle);
            lock (this.Given)
            {
                this.Given.Add(given);
            }

            return BundleName().Match(given).Groups[1].Value;
        }

        [GeneratedRegex(@"^echo-(.+)-linux-(x64|arm64)\.tar\.gz$")]
        private static partial Regex BundleName();

        [GeneratedRegex("^[0-9a-f]{32}$")]
        private static partial Regex HarnessId();
    }

    /// <summary>What the provider logged, a line a record, its level first.</summary>
    private sealed class ListLogger : ILogger<LocalProvider>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (this.Lines)
            {
                this.Lines.Add($"{logLevel}: {formatter(state, exception)}");
            }
        }
    }
}
