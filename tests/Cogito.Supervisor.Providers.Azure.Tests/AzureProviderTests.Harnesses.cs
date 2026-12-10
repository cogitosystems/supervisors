using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// Harness actions (feature 0061 R5): each acts on one gateway on the machine's running VM, and never makes, starts, stops
// or deletes it.
public sealed partial class AzureProviderTests
{
    // Scenario: A deploy installs the harness's gateway on its machine's VM
    [Test]
    public async Task ADeployInstallsTheGatewayOnTheMachinesVm()
    {
        this.cloud.Add(Assignments.Machine);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAzureCloud.AgentReadyAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.RunAsync)));
        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "fetch", "install", "delete", "status"], CollectionOrdering.Matching);
        var install = this.cloud.Runs.Single(run => run.ProtectedParameters.Count > 0);
        await Assert.That(install.Parameters[RunCommandLauncher.ArgumentsParameter]).StartsWith("install --bundle ");
        await Assert.That(install.ProtectedParameters).IsEquivalentTo(new Dictionary<string, string> { [RunCommandLauncher.InputParameter] = FakeWork.Key });
        await Assert.That(this.cloud.Runs.SelectMany(run => run.Parameters.Values).Any(value => value.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness)).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, true));
        await Assert.That(work.Reports[^1]).IsEqualTo((WorkPhases.Started, "The gateway is started at version 1.2.0.", (string?)null));
    }

    [Test]
    public async Task ADeployGivenAgainDoesNothingNew()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "status"], CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task AFirstDeployOfADisabledHarnessLeavesItsGatewayStoppedAndTheVmRunning()
    {
        this.cloud.Add(Assignments.Machine);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, run: "stopped")), CancellationToken.None);

        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness)).IsEqualTo(new GatewayStatus("1.2.0", "cogito2", true, false));
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeallocateAsync));
    }

    // Scenario: harness A and then harness B deployed on M: both on machine-<M>, no second server, nothing of A's purged
    [Test]
    public async Task TwoHarnessesOnOneVmEachHaveTheirOwnKeyAndGateway()
    {
        this.cloud.Add(Assignments.Machine);
        var provider = this.Provider();

        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);
        var before = this.vms.Targets.Count;
        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: Assignments.Other, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Vm]);
        await Assert.That(this.vms.Targets.Skip(before).All(target => target.Harness == Assignments.Other)).IsTrue();
        await Assert.That(this.vms.Targets.Select(target => target.Target)).DoesNotContain("purge");
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Harness)]).IsEqualTo(this.keys.Values[Assignments.Harness]);
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Other)]).IsEqualTo(this.keys.Values[Assignments.Other]);
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Harness)]).IsNotEqualTo(this.vms.StoreKeys[(Vm, Assignments.Other)]);
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).Active).IsTrue();
        await Assert.That(this.vms.Gateway(Vm, Assignments.Other).Active).IsTrue();
    }

    // Scenario: No server for machine M: harness A's deploy fails and nothing is made
    [Test]
    public async Task ADeployOnAMachineWithNoServerFailsAndMakesNothing()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
    }

    [Test]
    [Arguments(WorkAssignment.Update)]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Stop)]
    public async Task EveryOtherHarnessActionOnAMachineWithNoServerFails(string action)
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
    }

    // Scenario: machine M's server deallocated: a harness's action fails, remove included, and starts nothing
    [Test]
    [Arguments(WorkAssignment.Deploy, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Update, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Restart, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Start, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Stop, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Remove, nameof(VmPower.Deallocated))]
    [Arguments(WorkAssignment.Start, nameof(VmPower.Stopped))]
    [Arguments(WorkAssignment.Remove, nameof(VmPower.Stopped))]
    public async Task AHarnessActionOnAStoppedVmFails(string action, string stopped)
    {
        var power = Enum.Parse<VmPower>(stopped);
        this.cloud.Add(Assignments.Machine, power);
        this.keys.Keys.Add(Assignments.Harness);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Vm} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.keys.Keys).IsEquivalentTo([Assignments.Harness]);
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(power);
    }

    // Scenario: A VM named for the machine but tagged as another's (or not at all) is never touched
    [Test]
    [Arguments(WorkAssignment.Deploy, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Update, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Restart, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Stop, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Start, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Remove, "0123456789abcdef0123456789abcdef")]
    [Arguments(WorkAssignment.Remove, null)]
    public async Task AVmTaggedAsAnotherMachinesIsNeverTouchedByAHarnessAction(string action, string? tag)
    {
        this.cloud.Add(Assignments.Machine, tag: tag);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Vm} in harnesses is tagged cogito-machine={tag ?? "(none)"}, not machine {Assignments.Machine}'s: nothing was done.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm} in harnesses is tagged cogito-machine=", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AnAgentThatIsNeverReadyFailsTheActionAfterTenMinutes()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentReady = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("did not report ready within 10 minutes");
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // ADR-0075: a harness stopped leaves its machine's VM running, and every other gateway on it as it was
    [Test]
    public async Task StoppingAHarnessStopsItsGatewayAndLeavesTheVmRunning()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Gateways[(Vm, Assignments.Other)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).Active).IsFalse();
        await Assert.That(this.vms.Gateway(Vm, Assignments.Other).Active).IsTrue();
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeallocateAsync));
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    public async Task StartingAHarnessStartsItsGatewayAlone()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "start", "status"], CollectionOrdering.Matching);
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).Active).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task UpdatingADisabledHarnessUpgradesItAndLeavesItStopped()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.3.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "fetch", "upgrade", "delete", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.vms.Fetched).IsEquivalentTo([Assignments.Sha256("1.3.0", "linux-x64")]);
        await Assert.That(this.vms.Deleted).IsEquivalentTo([Assignments.Sha256("1.3.0", "linux-x64")]);
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness)).IsEqualTo(new GatewayStatus("1.3.0", "cogito2", true, false));
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    public async Task AnArmVmFetchesItsArmBundle()
    {
        this.cloud.Add(Assignments.Machine, size: "Standard_D2ps_v5", architecture: "arm64");

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None);

        await Assert.That(this.vms.Fetched).IsEquivalentTo([Assignments.Sha256("1.2.0", "linux-arm64")]);
    }

    [Test]
    public async Task ARestartRunsSetupsRestartAndLeavesTheVmAsItIs()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Runtime = "running";
        this.vms.Sandbox = "ready";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Restart));

        await this.Provider().RestartAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "restart", "status"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeallocateAsync));
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is started at version 1.2.0; its runtime is running, and its sandbox is ready.");
    }

    // #27: a deploy reads status again through Run Command, and its report names the runtime and sandbox
    [Test]
    public async Task ADeployReportsTheRuntimeAndSandboxItsStatusSaysAfterward()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Runtime = "waiting";
        this.vms.Sandbox = "unavailable";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1].Message).IsEqualTo(
            "The gateway is started at version 1.2.0; its runtime is waiting for its configuration, and its sandbox is unavailable.");
    }

    // #27, Scenario: The second status fails
    [Test]
    public async Task ASecondStatusThatFailsIsLoggedAndTheStartIsStillDone()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, false);
        this.vms.StatusAgain = new RunResult(1, "error: systemctl is not answering.", false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        await Assert.That(work.Reports[^1]).IsEqualTo((WorkPhases.Started, "The gateway is started at version 1.2.0.", (string?)null));
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith($"Warning: Harness {Assignments.Harness}'s gateway is started, but its status could not be read again", StringComparison.Ordinal))).IsTrue();
    }

    // #27, Scenario: A stopped harness is not read again
    [Test]
    public async Task AnUpdateLeavingAHarnessStoppedReadsItsStatusOnce()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.2.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts().Count(script => script == "status")).IsEqualTo(1);
        await Assert.That(work.Reports[^1].Message).IsEqualTo("The gateway is installed at version 1.2.0, and stopped.");
    }

    [Test]
    public async Task AHarnessThatIsNotAGuidFailsBeforeAzureIsAsked()
    {
        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: "../etc")), CancellationToken.None));
        await Assert.That(this.cloud.Calls).IsEmpty();
    }
}
