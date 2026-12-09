using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>
/// The azure provider's actions (R4 to R7, R10 to R12) against a fake Azure whose VMs run a fake Setup: a VM per harness,
/// found by name and acted on only when tagged as the harness's, made with its network, started before Setup runs and
/// deallocated when its harness is left stopped, and deleted to remove it; and, as on local, a harness left started has its
/// status read again through Run Command and its runtime and sandbox reported (#27, ADR-0041); and its machines are its
/// harnesses' VMs, each read with Setup's machine-status when it runs, under the lock its harness's actions take (#29,
/// ADR-0043); and its machine work is Setup's machine targets through Run Command on a running VM, and a reboot Azure's own
/// restart, under the same lock (#29, ADR-0044).
/// </summary>
public sealed class AzureProviderTests
{
    private static readonly AzureOptions Options = new(Guid.Parse("00000000-0000-0000-0000-000000000001"), "harnesses");

    internal static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment(
            "westeurope",
            null,
            null,
            [
                new ConfiguredSize("small", null, null, "Standard_B2s", false),
                new ConfiguredSize("large", null, null, "Standard_D4s_v5", true),
                new ConfiguredSize("arm", null, null, "Standard_D2ps_v5", false),
                new ConfiguredSize("gone", null, null, "Standard_Retired", false),
            ]),
    ]);

    private readonly FakeAzureCloud cloud = new();
    private readonly FakeVms vms = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new();
    private readonly FakeHarnessKeys keys;

    public AzureProviderTests()
    {
        this.keys = new FakeHarnessKeys(this.cloud);
        this.cloud.Runner = this.vms.Run;
        this.cloud.Sizes["westeurope"] =
        [
            new ProviderType("Standard_B2s", new SizeSpecification(2, 4096, 64, null, "x64", "linux")),
            new ProviderType("Standard_D4s_v5", new SizeSpecification(4, 16384, 64, null, "x64", "linux")),
            new ProviderType("Standard_D2ps_v5", new SizeSpecification(2, 8192, 64, null, "arm64", "linux")),
        ];
    }

    private static string Vm => Assignments.Vm;

    // A removed harness whose archive a restore reads the key of (feature 0036).
    private const string Archived = "5e0b9a7c3d2f41e8b6a4c2d0e8f6a4b2";

    // Scenario: A first deploy makes the harness's VM and installs its gateway
    [Test]
    public async Task AFirstDeployMakesTheVmAndInstallsItsGateway()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.2.0", size: "small"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.NetworksMade).IsEquivalentTo(["westeurope"]);
        var made = this.cloud.Created.Single();
        await Assert.That(made.Name).IsEqualTo(Vm);
        await Assert.That(made.Harness).IsEqualTo(Assignments.Harness);
        await Assert.That(made.Region).IsEqualTo("westeurope");
        await Assert.That(made.Size).IsEqualTo("Standard_B2s");
        await Assert.That(made.Architecture).IsEqualTo("x64");
        await Assert.That(made.UserData).Contains(Assignments.Address("1.2.0", "linux-x64"));
        await Assert.That(made.UserData).Contains(Assignments.Sha256("1.2.0", "linux-x64"));
        await Assert.That(made.UserData).DoesNotContain(FakeWork.Key);

        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning && report.Reference == $"{Vm} (westeurope, Standard_B2s, TPM)")).IsTrue();

        // its agent and cloud-init first, then Setup's status, install, and status again for the report: install leaves it
        // started
        await Assert.That(this.cloud.Calls).Contains(nameof(IAzureCloud.AgentReadyAsync));
        await Assert.That(this.Scripts()).IsEquivalentTo(
            ["cloud-init", "status", "fetch", "install", "delete", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var install = this.cloud.Runs.Single(run => run.ProtectedParameters.Count > 0);
        await Assert.That(install.Parameters[RunCommandLauncher.ArgumentsParameter]).StartsWith("install --bundle ");
        await Assert.That(install.ProtectedParameters).IsEquivalentTo(new Dictionary<string, string> { [RunCommandLauncher.InputParameter] = FakeWork.Key });
        await Assert.That(this.cloud.Runs.SelectMany(run => run.Parameters.Values).Any(value => value.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();

        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0.");
        await Assert.That(this.vms.Gateway(Vm)).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, true));
        await Assert.That(this.logger.Lines).Contains($"Information: Made {Vm} for harness {Assignments.Harness}: Standard_B2s in westeurope, with a vTPM.");
    }

    [Test]
    public async Task ADeployOfNoSizeMakesTheEnvironmentsDefault()
    {
        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: null)), CancellationToken.None);

        await Assert.That(this.cloud.Created.Single().Size).IsEqualTo("Standard_D4s_v5");
    }

    [Test]
    public async Task AnArmSizeIsMadeArm64WithItsBundle()
    {
        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm")), CancellationToken.None);

        var made = this.cloud.Created.Single();
        await Assert.That(made.Architecture).IsEqualTo("arm64");
        await Assert.That(made.UserData).Contains(Assignments.Address("1.2.0", "linux-arm64"));
        await Assert.That(this.vms.Fetched).IsEquivalentTo([Assignments.Sha256("1.2.0", "linux-arm64")]);
    }

    [Test]
    public async Task AReleaseWithNoBundleForTheSizeFailsBeforeAnythingIsMade()
    {
        var assignment = Assignments.Of(WorkAssignment.Deploy, size: "arm") with
        {
            Bundles = [new WorkBundle("linux-x64", Assignments.Address("1.2.0", "linux-x64"), Assignments.Sha256("1.2.0", "linux-x64"))],
        };

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(assignment), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("no bundle for linux-arm64");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    // Scenario: A deploy given again finds the VM and does nothing new
    [Test]
    public async Task ADeployGivenAgainFindsTheVmAndDoesNothingNew()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.Networks.Add("westeurope");
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.Scripts()).IsEquivalentTo(["cloud-init", "status", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: A deploy whose size is not in the catalogue fails
    [Test]
    public async Task ADeployWhoseSizeIsNotInTheCatalogueFailsAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "huge")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("westeurope offers no size \"huge\"");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task ADeployOfASizeAzureNoLongerOffersFailsNamingItsType()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("Standard_Retired, which Azure doesn't offer");
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task ADeployToAnEnvironmentTheSupervisorDoesNotDeclareFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, environment: "northeurope")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("names no environment");
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    // Scenario: A VM of the harness's name that isn't tagged as its own is never touched
    [Test]
    [Arguments(WorkAssignment.Deploy, null)]
    [Arguments(WorkAssignment.Update, null)]
    [Arguments(WorkAssignment.Restart, null)]
    [Arguments(WorkAssignment.Stop, null)]
    [Arguments(WorkAssignment.Start, null)]
    [Arguments(WorkAssignment.Remove, null)]
    [Arguments(WorkAssignment.Remove, "0123456789abcdef0123456789abcdef")]
    public async Task AVmOfTheHarnesssNameNotTaggedAsItsOwnIsNeverTouched(string action, string? tag)
    {
        this.cloud.Add(Assignments.Harness, tag: tag);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action, new FakeWork(Assignments.Of(action))));

        await Assert.That(failed!.Message).IsEqualTo($"{Vm} in harnesses is not this harness's VM: nothing was done.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm} in harnesses is tagged", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: A bootstrap that failed on an empty VM is undone
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABootstrapThatFailedOnAnEmptyVmIsUndone(bool launcherPlaced)
    {
        this.vms.Bootstrap = 1;
        this.vms.LauncherPlaced = launcherPlaced;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("the next attempt makes it again");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Calls).Contains(nameof(IAzureCloud.DeleteAsync));
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm}'s bootstrap failed", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.logger.Lines).Contains($"Information: Deleted {Vm} for harness {Assignments.Harness}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task ABootstrapThatFailedWhereSomethingIsInstalledIsLoggedAndTheActionGoesOn()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, false);
        this.vms.Bootstrap = 1;
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Vms.ContainsKey(Vm)).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm}'s bootstrap failed", StringComparison.Ordinal) && line.Contains("going on", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AnAgentThatIsNeverReadyFailsTheActionAfterTenMinutes()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.AgentReady = false;

        var acting = this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None);
        while (!acting.IsCompleted)
        {
            var seen = this.cloud.Calls.Count;
            this.time.Advance(AzureProvider.AgentPoll);
            for (var spin = 0; spin < 1000 && !acting.IsCompleted && this.cloud.Calls.Count == seen; spin++)
            {
                await Task.Delay(1);
            }
        }

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => acting);
        await Assert.That(failed!.Message).Contains("did not report ready within 10 minutes");
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // Scenario: Azure refuses the size for capacity or quota
    [Test]
    public async Task AzureRefusingTheSizeFailsTheDeployWithItsMessageLeavingOnlyTheNetwork()
    {
        this.cloud.CreateFailure = new WorkFailedException("Azure refused: SkuNotAvailable: The requested VM size Standard_B2s is currently not available in location 'westeurope'.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("SkuNotAvailable");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["westeurope"]);
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // Scenario: Stopping a harness deallocates its VM
    [Test]
    public async Task StoppingAHarnessDeallocatesItsVm()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
        await Assert.That(this.cloud.Calls[^1]).IsEqualTo(nameof(IAzureCloud.DeallocateAsync));
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
        await Assert.That(this.logger.Lines).Contains($"Information: Deallocated {Vm} for harness {Assignments.Harness}: Standard_B2s in westeurope.");
    }

    // Scenario: Stopping a harness already deallocated changes nothing
    [Test]
    public async Task StoppingAHarnessAlreadyDeallocatedChangesNothing()
    {
        this.cloud.Add(Assignments.Harness, VmPower.Deallocated);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    public async Task StoppingAHarnessWhoseVmIsPoweredOffDeallocatesItWithoutSetup()
    {
        this.cloud.Add(Assignments.Harness, VmPower.Stopped);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Stopped);
    }

    // Scenario: Starting a harness starts its VM first
    [Test]
    public async Task StartingAHarnessStartsItsVmFirst()
    {
        this.cloud.Add(Assignments.Harness, VmPower.Deallocated);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        var calls = this.cloud.Calls;
        await Assert.That(calls.IndexOf(nameof(IAzureCloud.StartAsync))).IsLessThan(calls.IndexOf(nameof(IAzureCloud.AgentReadyAsync)));
        await Assert.That(calls.IndexOf(nameof(IAzureCloud.AgentReadyAsync))).IsLessThan(calls.IndexOf(nameof(IAzureCloud.RunAsync)));
        await Assert.That(this.Scripts()).IsEquivalentTo(["cloud-init", "status", "start", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.vms.Gateway(Vm).Active).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.logger.Lines).Contains($"Information: Started {Vm} for harness {Assignments.Harness}: Standard_B2s in westeurope.");
    }

    // Scenario: Updating a disabled harness boots, upgrades and deallocates it
    [Test]
    public async Task UpdatingADisabledHarnessBootsUpgradesAndDeallocatesIt()
    {
        this.cloud.Add(Assignments.Harness, VmPower.Deallocated);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.3.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Calls.First(call => call is nameof(IAzureCloud.StartAsync) or nameof(IAzureCloud.RunAsync))).IsEqualTo(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.Scripts()).IsEquivalentTo(["cloud-init", "status", "fetch", "upgrade", "delete", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.vms.Fetched).IsEquivalentTo([Assignments.Sha256("1.3.0", "linux-x64")]);
        await Assert.That(this.vms.Deleted).IsEquivalentTo([Assignments.Sha256("1.3.0", "linux-x64")]);
        await Assert.That(this.vms.Gateway(Vm)).IsEqualTo(new GatewayStatus("1.3.0", "cogito2", true, false));
        await Assert.That(this.cloud.Calls[^1]).IsEqualTo(nameof(IAzureCloud.DeallocateAsync));
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    public async Task AFirstDeployOfADisabledHarnessLeavesItsVmDeallocated()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, run: "stopped"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.vms.Gateway(Vm)).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, false));
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
    }

    [Test]
    public async Task ARestartOfARunningVmRunsSetupsRestartAndLeavesItRunning()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["cloud-init", "status", "restart", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeallocateAsync));
    }

    // #27: a deploy reads status again through Run Command, and its report names the runtime and sandbox
    [Test]
    public async Task ADeployReportsTheRuntimeAndSandboxItsStatusSaysAfterward()
    {
        this.vms.Runtime = "waiting";
        this.vms.Sandbox = "unavailable";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.2.0", size: "small"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo(
            "The gateway is started at version 1.2.0; its runtime is waiting for its configuration, and its sandbox is unavailable.");
    }

    [Test]
    public async Task ARestartReportsARuntimeRunningAndASandboxReady()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Runtime = "running";
        this.vms.Sandbox = "ready";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Restart));

        await this.Provider().RestartAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0; its runtime is running, and its sandbox is ready.");
    }

    // #27, Scenario: The second status fails
    [Test]
    public async Task ASecondStatusThatFailsIsLoggedAndTheStartIsStillDone()
    {
        this.cloud.Add(Assignments.Harness, VmPower.Deallocated);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, false);
        this.vms.Runtime = "failed";
        this.vms.StatusAgain = new RunResult(1, "error: systemctl is not answering.", false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["cloud-init", "status", "start", "status"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0.");
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith($"Warning: Harness {Assignments.Harness}'s gateway is started, but its status could not be read again", StringComparison.Ordinal))).IsTrue();
    }

    // #27, Scenario: A stopped harness is not read again
    [Test]
    public async Task AnUpdateLeavingAHarnessStoppedReadsItsStatusOnce()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Runtime = "running";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.2.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts().Count(script => script == "status")).IsEqualTo(1);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is installed at version 1.2.0, and stopped.");
    }

    // Scenario: Removing a harness deletes its VM and everything made with it
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RemovingAHarnessDeletesItsVmWhateverKeepDataSays(bool keepData)
    {
        this.cloud.Add(Assignments.Harness, VmPower.Deallocated);
        this.cloud.Networks.Add("westeurope");
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Select(report => report.Phase)).IsEquivalentTo([WorkPhases.Removing, WorkPhases.Gone], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.cloud.Calls).IsEquivalentTo(
            [nameof(IAzureCloud.FindAsync), nameof(IAzureCloud.DeleteAsync), nameof(IAzureCloud.FindVaultAsync), nameof(IAzureCloud.RevokeSecretAsync), "Keys.DeleteAsync"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Vm} is deleted, with its disk, network interface and address.");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["westeurope"]);
    }

    // Scenario: Removing a harness with no VM is done
    [Test]
    public async Task RemovingAHarnessWithNoVmIsDone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(work.Reports.Single().Message).IsEqualTo($"There is no VM for harness {Assignments.Harness} in harnesses.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo(
            [nameof(IAzureCloud.FindAsync), nameof(IAzureCloud.FindVaultAsync), nameof(IAzureCloud.RevokeSecretAsync), "Keys.DeleteAsync"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Feature 0010 R23. Scenario: An azure supervisor-custody deploy seals the key and grants nothing
    [Test]
    public async Task ASupervisorHeldKeyIsMadeBeforeTheVmAndSealedToIt()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Made]);
        await Assert.That(this.cloud.Calls.IndexOf("Keys.EnsureAsync")).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.CreateAsync)));
        await Assert.That(this.cloud.Created.Single().TrustedLaunch).IsTrue();
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.FindVaultAsync));
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Keeping harness {Assignments.Harness}'s store key in {FakeHarnessKeys.VaultName}.")).IsTrue();

        // install-key, then install with the connection key on standard input and the store key sealed to the VM
        var launched = this.cloud.Runs.Where(run => run.Script == RunCommandLauncher.Script).Select(run => run.Parameters[RunCommandLauncher.ArgumentsParameter]).ToList();
        await Assert.That(launched.IndexOf($"install-key --harness {Assignments.Harness}")).IsGreaterThanOrEqualTo(0);
        var install = this.cloud.Runs.Single(run => run.ProtectedParameters.Count > 0);
        await Assert.That(install.Parameters[RunCommandLauncher.ArgumentsParameter]).Contains(" --key - --store-key-sealed ");
        await Assert.That(install.ProtectedParameters[RunCommandLauncher.InputParameter]).DoesNotContain(this.keys.Values[Assignments.Harness]);
        await Assert.That(this.vms.StoreKeys[Vm]).IsEqualTo(this.keys.Values[Assignments.Harness]);
        await Assert.That(this.cloud.Runs.Any(run => run.Parameters.Values.Concat(run.ProtectedParameters.Values).Any(value => value.Contains(this.keys.Values[Assignments.Harness], StringComparison.Ordinal)))).IsFalse();
        await Assert.That(this.vms.Gateway(Vm).KeySource).IsEqualTo("systemd");
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: A Setup without install-key (feature 0010 R24)
    [Test]
    public async Task ASetupBeforeContract24FailsTheWorkSayingItIsTooOld()
    {
        this.vms.KnowsInstallKey = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("predates launcher contract 2.4 and can't take a sealed key");
        await Assert.That(failed.Message).Contains("make a newer release current");
        await Assert.That(this.vms.Gateway(Vm).Installed).IsNull();
        await Assert.That(this.vms.Deleted).IsNotEmpty();
    }

    [Test]
    public async Task ACogito2HeldKeyIsNeitherMadeNorSealed()
    {
        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.Cogito2Custody)), CancellationToken.None);

        await Assert.That(this.cloud.Calls.Any(call => call.StartsWith("Keys.", StringComparison.Ordinal) || call is nameof(IAzureCloud.FindVaultAsync))).IsFalse();
        await Assert.That(this.cloud.Runs.Any(run => run.Parameters.Values.Any(value => value.Contains("install-key", StringComparison.Ordinal) || value.Contains("sealed", StringComparison.Ordinal)))).IsFalse();
    }

    // Scenario: A VM #31 granted keeps its grant until removed, and its kept key is sealed to it
    [Test]
    public async Task AFoundVmIsSealedItsKeptKeyAndNoGrantChanges()
    {
        this.cloud.Add(Assignments.Harness);
        this.keys.Keys.Add(Assignments.Harness);
        this.keys.Values[Assignments.Harness] = Convert.ToBase64String(new byte[32]);
        var granted = FakeAzureCloud.PrincipalOf(Vm);
        this.cloud.Grants[$"harness-{Assignments.Harness}"] = [granted];

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Kept]);
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Grants[$"harness-{Assignments.Harness}"]).IsEquivalentTo([granted]);
        await Assert.That(this.vms.StoreKeys[Vm]).IsEqualTo(Convert.ToBase64String(new byte[32]));
    }

    // Scenario: Deploying again changes nothing, and an upgrade reads and seals no key
    [Test]
    public async Task AnUpdateOfASupervisorHeldHarnessKeepsItsKeyAndSealsNone()
    {
        var provider = this.Provider();
        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);
        this.cloud.Runs.Clear();

        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.3.0", custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Made, HarnessKey.Kept], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.cloud.Created.Count).IsEqualTo(1);
        await Assert.That(this.keys.Read).IsEquivalentTo([Assignments.Harness]);
        var upgrade = this.cloud.Runs.Single(run => run.Parameters.GetValueOrDefault(RunCommandLauncher.ArgumentsParameter)?.StartsWith("upgrade ", StringComparison.Ordinal) == true);
        await Assert.That(upgrade.Parameters[RunCommandLauncher.ArgumentsParameter]).DoesNotContain("sealed");
        await Assert.That(this.cloud.Runs.Any(run => run.Parameters.GetValueOrDefault(RunCommandLauncher.ArgumentsParameter)?.StartsWith("install-key ", StringComparison.Ordinal) == true)).IsFalse();
        await Assert.That(this.vms.Gateway(Vm).Installed).IsEqualTo("1.3.0");
    }

    [Test]
    public async Task ADeletedKeyIsRecoveredNotMadeAgain()
    {
        this.keys.Deleted.Add(Assignments.Harness);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Recovered]);
    }

    // Scenario: A vault that refuses the key fails the work before anything is made
    [Test]
    public async Task AVaultThatRefusesTheKeyFailsBeforeAVmIsMade()
    {
        this.keys.Failure = new WorkFailedException("The vault https://cogito-vault.vault.azure.net/ refused to keep harness's store key: 403 Forbidden.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("403");
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
    }

    [Test]
    public async Task AVaultTheIdentityCannotFindFailsTheRemovalNamingReader()
    {
        this.cloud.VaultId = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains($"The vault {FakeHarnessKeys.VaultName} is not one of subscription");
        await Assert.That(failed.Message).Contains("Reader");
    }

    // Scenario: An azure size without Trusted Launch is a weak host (feature 0010 R23)
    [Test]
    public async Task ASizeWithoutTrustedLaunchIsMadeWithoutAndItsReferenceSaysNoTpm()
    {
        this.cloud.NoTrustedLaunch.Add("Standard_B2s");
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Created.Single().TrustedLaunch).IsFalse();
        await Assert.That(work.Reports.First(report => report.Reference is not null).Reference).EndsWith(", no TPM)");
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning: ", StringComparison.Ordinal) && line.Contains("weak host", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: Removing a VM that #31 granted takes the grant (feature 0010 R23), whatever its custody and keep_data
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RemovingAHarnessDeletesItsKeyAndItsGrants(bool keepData)
    {
        this.cloud.Add(Assignments.Harness);
        this.keys.Keys.Add(Assignments.Harness);
        this.cloud.Grants[$"harness-{Assignments.Harness}"] = [FakeAzureCloud.PrincipalOf(Vm)];
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted).IsEquivalentTo([Assignments.Harness]);
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAzureCloud.DeleteAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.RevokeSecretAsync)));
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Vm} is deleted, with its disk, network interface and address, and its store key, harness-{Assignments.Harness}, is deleted.");
    }

    [Test]
    public async Task RemovingAHarnessWithNoVmStillDeletesItsKey()
    {
        this.keys.Keys.Add(Assignments.Harness);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(work.Reports.Single().Message).IsEqualTo($"There is no VM for harness {Assignments.Harness} in harnesses, and its store key, harness-{Assignments.Harness}, is deleted.");
    }

    // Feature 0036 R7. Scenario: A removal told to keep the key keeps it, whatever keep_data says
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARemovalToldToKeepTheKeyKeepsIt(bool keepData)
    {
        this.cloud.Add(Assignments.Harness);
        this.keys.Keys.Add(Assignments.Harness);
        this.cloud.Grants[$"harness-{Assignments.Harness}"] = [FakeAzureCloud.PrincipalOf(Vm)];
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData, custody: WorkAssignment.SupervisorCustody, keepKey: true));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.keys.Keys).IsEquivalentTo([Assignments.Harness]);
        await Assert.That(this.cloud.Calls).DoesNotContain("Keys.DeleteAsync");
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Vm} is deleted, with its disk, network interface and address, and its store key, harness-{Assignments.Harness}, is kept.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness deletes the key it read
    [Test]
    public async Task RemovingARestoredHarnessDeletesTheKeyItRead()
    {
        this.cloud.Add(Assignments.Harness);
        this.keys.Keys.Add(Archived);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted).IsEquivalentTo([Archived]);
        await Assert.That(work.Reports[^1].Message).EndsWith($", and its store key, harness-{Archived}, is deleted.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness whose key is still needed
    [Test]
    public async Task RemovingARestoredHarnessWhoseKeyIsNeededKeepsIt()
    {
        this.keys.Keys.Add(Archived);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived, keepKey: true));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEquivalentTo([Archived]);
        await Assert.That(work.Reports.Single().Message).IsEqualTo($"There is no VM for harness {Assignments.Harness} in harnesses, and its store key, harness-{Archived}, is kept.");
    }

    // Feature 0036 R5, R6. Scenario: A restore reads the key it names and makes none
    [Test]
    public async Task ARestoreReadsTheKeyItNamesAndMakesNone()
    {
        this.keys.Keys.Add(Archived);
        this.keys.Values[Archived] = Convert.ToBase64String(new byte[32]);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEmpty();
        await Assert.That(this.keys.Keys).IsEquivalentTo([Archived]);
        await Assert.That(this.cloud.Calls.IndexOf("Keys.RequireAsync")).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.CreateAsync)));
        await Assert.That(this.keys.Read).IsEquivalentTo([Archived]);
        await Assert.That(this.vms.StoreKeys[Vm]).IsEqualTo(Convert.ToBase64String(new byte[32]));
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Using harness {Assignments.Harness}'s store key, harness-{Archived}, in {FakeHarnessKeys.VaultName}; none is made.")).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Feature 0036 R5. Scenarios: A restore whose key is absent, or deleted, fails before a VM is made
    [Test]
    [Arguments(false, "is not in the vault")]
    [Arguments(true, "is deleted from the vault")]
    public async Task ARestoreWhoseKeyIsNotThereFailsBeforeAVmIsMade(bool deleted, string why)
    {
        if (deleted)
        {
            this.keys.Deleted.Add(Archived);
        }

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"Harness {Assignments.Harness}'s store key, harness-{Archived}, {why}.");
        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted.Contains(Archived)).IsEqualTo(deleted);
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
    }

    // Feature 0036 R3. Scenario: key_of naming the harness itself is its own key
    [Test]
    public async Task KeyOfNamingTheHarnessItselfKeepsRecoversOrMakesItsKey()
    {
        this.keys.Deleted.Add(Assignments.Harness);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Assignments.Harness)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Recovered]);
        await Assert.That(this.cloud.Calls).DoesNotContain("Keys.RequireAsync");
    }

    // Scenario: An action on a harness with no VM fails
    [Test]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Update)]
    [Arguments(WorkAssignment.Stop)]
    [Arguments(WorkAssignment.Start)]
    public async Task AnActionOnAHarnessWithNoVmFails(string action)
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action, new FakeWork(Assignments.Of(action))));

        await Assert.That(failed!.Message).IsEqualTo($"There is no VM for harness {Assignments.Harness}: deploy it first.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
    }

    [Test]
    public async Task AHarnessThatIsNotAGuidFailsBeforeAzureIsAsked()
    {
        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: "../etc")), CancellationToken.None));
        await Assert.That(this.cloud.Calls).IsEmpty();
    }

    // R10: actions for different harnesses run at once.
    [Test]
    public async Task ActionsForDifferentHarnessesRunAtOnce()
    {
        var other = Guid.NewGuid().ToString("N");
        var both = new TaskCompletionSource();
        var waiting = 0;
        this.cloud.Runner = run =>
        {
            if (run.Script == AzureProvider.ReadyScript && Interlocked.Increment(ref waiting) == 2)
            {
                both.SetResult();
            }

            if (run.Script == AzureProvider.ReadyScript)
            {
                // each waits until both are here: one action at a time would never get past this
                both.Task.Wait(TimeSpan.FromSeconds(10));
            }

            return this.vms.Run(run);
        };
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(other);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Gateways[$"harness-{other}"] = new GatewayStatus("1.2.0", "cogito2", true, true);

        var provider = this.Provider();
        var first = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        var second = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart, harness: other)), CancellationToken.None));
        await Task.WhenAll(first, second);

        await Assert.That(both.Task.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    public async Task TheUserDataFetchesChecksAndPlacesSetupAndHoldsNoCredential()
    {
        var bundle = new WorkBundle("linux-x64", "https://releases.example/it's/echo.tar.gz", Assignments.Sha256("1.2.0", "linux-x64"));

        var script = CloudInit.Render(bundle);

        await Assert.That(script).StartsWith("#!/bin/sh\n");
        await Assert.That(script).Contains("url='https://releases.example/it'\\''s/echo.tar.gz'");
        await Assert.That(script).Contains($"sha256={bundle.Sha256}");
        await Assert.That(script).Contains("curl -fsSL --retry 10");
        await Assert.That(script).Contains("sha256sum -c");
        await Assert.That(script).Contains("install -o root -g root -m 0755 \"$work/bundle/setup/Cogito2.Gateway.Setup\" /usr/local/sbin/cogito-gateway-setup");
        await Assert.That(script).DoesNotContain("\r");
    }

    [Test]
    public async Task ItsTypesAreAzuresSizesOfTheRegion()
    {
        var types = await this.Provider().TypesAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(types.Select(type => type.Type)).IsEquivalentTo(["Standard_B2s", "Standard_D4s_v5", "Standard_D2ps_v5"]);
    }

    // Feature 0029, R5: a machine per VM in the group tagged as a harness's and named as its VM, whatever its power.
    [Test]
    public async Task ItsMachinesAreTheVmsTaggedAsHarnesses()
    {
        var stopped = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(stopped, VmPower.Deallocated);
        this.cloud.Vms["build-agent"] = new HarnessVm("build-agent", null, "westeurope", "Standard_B2s", "x64", VmPower.Running);
        this.cloud.Add(Guid.NewGuid().ToString("N"), tag: "someone-elses");

        var machines = await this.Provider().MachinesAsync(CancellationToken.None);

        await Assert.That(machines).IsEquivalentTo([Machine.OfHarness(Assignments.Harness), Machine.OfHarness(stopped)]);
    }

    // Scenario: An azure supervisor reports each running VM and skips a deallocated one
    [Test]
    public async Task ARunningVmIsReadWithMachineStatusThroughRunCommand()
    {
        this.cloud.Add(Assignments.Harness);

        var status = await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None);

        await Assert.That(status).IsEqualTo(this.vms.Machine);
        var read = this.cloud.Runs.Single();
        await Assert.That(read.Name).IsEqualTo(Vm);
        await Assert.That(read.Parameters[RunCommandLauncher.ArgumentsParameter]).IsEqualTo("machine-status");
        await Assert.That(read.Timeout).IsEqualTo(SetupActions.ReadTimeout);
    }

    [Test]
    [Arguments(nameof(VmPower.Deallocated))]
    [Arguments(nameof(VmPower.Stopped))]
    [Arguments(nameof(VmPower.Starting))]
    public async Task AVmThatIsNotRunningIsNotRead(string power)
    {
        this.cloud.Add(Assignments.Harness, Enum.Parse<VmPower>(power));

        var status = await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None);

        await Assert.That(status).IsNull();
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
    }

    [Test]
    public async Task AVmGoneOrWhoseAgentIsNotReadyIsNotRead()
    {
        await Assert.That(await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None)).IsNull();

        this.cloud.Add(Assignments.Harness);
        this.cloud.AgentReady = false;
        await Assert.That(await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None)).IsNull();
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // Scenario: An older Setup
    [Test]
    public async Task ASetupTooOldToKnowMachineStatusIsSaidSo()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Machine = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("too old to report the machine");
        await Assert.That(failed.Message).Contains("unknown target 'machine-status'");
    }

    // R5: a read of a VM waits for its harness's action under way, and one of another VM doesn't.
    [Test]
    public async Task AReadWaitsForTheActionOnItsVmAlone()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(other);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var provider = this.Provider();
        this.vms.Holding = new TaskCompletionSource();

        var restart = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        await this.vms.Entered.Task;
        var read = Task.Run(() => provider.StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None));

        // a negative with no later signal (ADR-0380): a read held back leaves nothing to observe until the action lets go
        await Task.Delay(100);
        await Assert.That(this.MachineReads(Vm)).IsEqualTo(0);

        this.vms.Holding.SetResult();
        await restart;
        await Assert.That(await read).IsNotNull();
        await Assert.That(this.MachineReads(Vm)).IsEqualTo(1);
        var scripts = this.Scripts().ToList();
        await Assert.That(scripts.IndexOf("machine-status")).IsGreaterThan(scripts.LastIndexOf("restart"));

        // with nothing holding it, another VM's machine is read at once
        this.vms.Holding = null;
        await Assert.That(await provider.StatusAsync(Machine.OfHarness(other), CancellationToken.None)).IsNotNull();
    }

    // Scenario: Configure (on a harness's machine)
    [Test]
    public async Task ConfigureRunsMachineConfigureOnTheHarnesssVm()
    {
        this.cloud.Add(Assignments.Harness);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Configure, maintenance: "security"));

        await this.Provider().ConfigureAsync(work, CancellationToken.None);

        var run = this.cloud.Runs.Single();
        await Assert.That(run.Name).IsEqualTo(Vm);
        await Assert.That(run.Parameters[RunCommandLauncher.ArgumentsParameter]).IsEqualTo("machine-configure --maintenance security");
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Running, (string?)"Configuring the machine's updates: security.")]);
    }

    // Scenario: Update
    [Test]
    public async Task UpdateRunsMachineUpdateOnTheHarnesssVm()
    {
        this.cloud.Add(Assignments.Harness);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Update));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        var run = this.cloud.Runs.Single();
        await Assert.That(run.Name).IsEqualTo(Vm);
        await Assert.That(run.Parameters[RunCommandLauncher.ArgumentsParameter]).IsEqualTo("machine-update");
        await Assert.That(run.Timeout).IsEqualTo(SetupActions.UpdateTimeout);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Running);
    }

    // Scenario: An azure reboot (the provider's half)
    [Test]
    public async Task ARebootRestartsTheVmThroughAzure()
    {
        this.cloud.Add(Assignments.Harness);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot));

        await this.Provider().RebootAsync(work, CancellationToken.None);

        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Rebooting, (string?)$"Restarting {Vm} through Azure.")]);
        await Assert.That(this.cloud.Restarted).IsEquivalentTo([Vm]);
        await Assert.That(this.cloud.Runs).IsEmpty();

        // its agent is waited for after the restart, so that the machine can be read
        await Assert.That(this.cloud.Calls.LastIndexOf(nameof(IAzureCloud.AgentReadyAsync))).IsGreaterThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.RestartAsync)));
        await Assert.That(this.logger.Lines).Contains($"Information: Restarted {Vm} for harness {Assignments.Harness}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task AnAgentNotBackAfterTheRestartIsLoggedAndFailsNothing()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.AgentReadyAfterRestart = false;

        var rebooting = this.Provider().RebootAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot)), CancellationToken.None);
        while (!rebooting.IsCompleted)
        {
            var seen = this.cloud.Calls.Count;
            this.time.Advance(AzureProvider.AgentPoll);
            for (var spin = 0; spin < 1000 && !rebooting.IsCompleted && this.cloud.Calls.Count == seen; spin++)
            {
                await Task.Delay(1);
            }
        }

        await rebooting;
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm}'s VM agent did not report ready within 10 minutes of its restart", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(nameof(VmPower.Deallocated))]
    [Arguments(nameof(VmPower.Stopped))]
    public async Task MachineWorkOnAStoppedHarnesssVmFailsAndDoesNotStartIt(string power)
    {
        this.cloud.Add(Assignments.Harness, Enum.Parse<VmPower>(power));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Update)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("its harness is stopped");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    [Test]
    public async Task MachineWorkWithNoVmOrNotAHarnesssFails()
    {
        var none = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().RebootAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot)), CancellationToken.None));
        await Assert.That(none!.Message).IsEqualTo($"There is no VM for harness {Assignments.Harness}: deploy it first.");

        var environment = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ConfigureAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Configure, harness: null, environment: "westeurope")), CancellationToken.None));
        await Assert.That(environment!.Message).IsEqualTo("This supervisor's machines are its harnesses' VMs, not environment westeurope's: nothing was run.");
        await Assert.That(this.cloud.Restarted).IsEmpty();
    }

    // Machine work on a VM waits for its harness's action under way.
    [Test]
    public async Task MachineWorkWaitsForTheActionOnItsVm()
    {
        this.cloud.Add(Assignments.Harness);
        this.vms.Gateways[Vm] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var provider = this.Provider();
        this.vms.Holding = new TaskCompletionSource();

        var restart = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        await this.vms.Entered.Task;
        var update = Task.Run(() => provider.UpdateAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Update)), CancellationToken.None));

        // a negative with no later signal (ADR-0380): work held back leaves nothing to observe until the action lets go
        await Task.Delay(100);
        await Assert.That(this.Scripts()).DoesNotContain("machine-update");

        this.vms.Holding.SetResult();
        await Task.WhenAll(restart, update);
        var scripts = this.Scripts().ToList();
        await Assert.That(scripts.IndexOf("machine-update")).IsGreaterThan(scripts.LastIndexOf("restart"));
    }

    private int MachineReads(string vm)
    {
        lock (this.cloud.Runs)
        {
            return this.cloud.Runs.Count(run => run.Name == vm && run.Script == RunCommandLauncher.Script && run.Parameters[RunCommandLauncher.ArgumentsParameter] == "machine-status");
        }
    }

    private IEnumerable<string> Scripts() =>
        this.cloud.Runs.Select(run =>
            run.Script == AzureProvider.ReadyScript ? "cloud-init"
            : run.Script == VmBundles.Script ? run.Parameters[VmBundles.ActionParameter]
            : run.Parameters[RunCommandLauncher.ArgumentsParameter].Split(' ')[0]);

    private Task Act(string action, IWorkReporter work)
    {
        var provider = this.Provider();
        return action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            _ => provider.RemoveAsync(work, CancellationToken.None),
        };
    }

    // Feature 0048, F3 (ADR-0065): an environment's location is the subscription, the resource group and the region's
    [Test]
    public async Task AnEnvironmentsLocationIsItsSubscriptionResourceGroupAndRegions()
    {
        var location = await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(location).IsEqualTo(Locations.OfScope("azure", "00000000-0000-0000-0000-000000000001", "harnesses", "westeurope"));
        await Assert.That(await this.Provider().LocationAsync(new ConfiguredEnvironment("northeurope", null, null, []), CancellationToken.None)).IsNotEqualTo(location);
        await Assert.That(this.cloud.Calls).IsEmpty();
    }

    private AzureProvider Provider() =>
        new(
            this.cloud,
            new ProviderContext(new ConfigurationBuilder().Build(), Path.GetTempPath(), this.logger, Catalogue),
            Options,
            new AzureSizes(this.cloud, this.time),
            this.keys,
            new Logger(this.logger),
            this.time);

    private sealed class Logger(ListLogger lines) : ILogger<AzureProvider>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Log(logLevel, eventId, state, exception, formatter);
    }
}
