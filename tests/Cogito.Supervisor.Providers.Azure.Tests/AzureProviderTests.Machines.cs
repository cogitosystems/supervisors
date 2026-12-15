using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// Machine work (feature 0061 R6, ADR-0075): start, stop (deallocate) and deprovision (delete) of the machine's VM, and its
// upkeep, maintain, update and reboot, on the running VM; its reads; and one lock per machine (R8).
public sealed partial class AzureProviderTests
{
    [Test]
    public async Task StartingAMachineStartsItsVmAndWaitsForItsAgent()
    {
        this.cloud.Add(Assignments.Machine, VmPower.Deallocated);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start));

        await this.Provider().StartAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAzureCloud.StartAsync))).IsLessThan(this.cloud.Calls.LastIndexOf(nameof(IAzureCloud.AgentReadyAsync)));
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Starting, (string?)$"Starting {Vm}; waiting up to 10 minutes for its agent.")]);
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.logger.Lines).Contains($"Information: Started {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task StartingAMachineRunningAlreadyIsDone()
    {
        this.cloud.Add(Assignments.Machine);

        await this.Provider().StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None);

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
    }

    // ADR-0075: a machine the platform stops is deallocated, so that it costs nothing
    [Test]
    [Arguments(nameof(VmPower.Running))]
    [Arguments(nameof(VmPower.Stopped))]
    public async Task StoppingAMachineDeallocatesItsVm(string power)
    {
        this.cloud.Add(Assignments.Machine, Enum.Parse<VmPower>(power));
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Stopping, (string?)$"Deallocating {Vm}.")]);
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.vms.Gateways.Keys).IsEquivalentTo([(Vm, Assignments.Harness)]);
        await Assert.That(this.logger.Lines).Contains($"Information: Deallocated {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task StoppingAMachineDeallocatedAlreadyIsDone()
    {
        this.cloud.Add(Assignments.Machine, VmPower.Deallocated);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Stopping, (string?)$"{Vm} is deallocated already.")]);
    }

    // Deprovisioning deletes the VM, whatever it holds, with its disk, NIC and address; the region's network stays
    [Test]
    public async Task DeprovisioningAMachineDeletesItsVmKeepingTheNetwork()
    {
        this.cloud.Add(Assignments.Machine, VmPower.Deallocated);
        this.cloud.Networks.Add("westeurope");
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));

        await this.Provider().DeprovisionAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["westeurope"]);
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Removing, (string?)$"Deleting {Vm}, with its disk, network interface and address.")]);
        await Assert.That(this.logger.Lines).Contains($"Information: Deleted {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task DeprovisioningAMachineWithNoVmIsDone()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));

        await this.Provider().DeprovisionAsync(work, CancellationToken.None);

        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Removing, (string?)$"There is no {Vm} in harnesses: it is deleted already.")]);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeleteAsync));
    }

    [Test]
    [Arguments(MachineAssignment.Start)]
    [Arguments(MachineAssignment.Stop)]
    [Arguments(MachineAssignment.Maintain)]
    [Arguments(MachineAssignment.Update)]
    [Arguments(MachineAssignment.Reboot)]
    public async Task MachineWorkOnAMachineWithNoVmFails(string action)
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(action));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
    }

    // Scenario: A server machine-<M> tagged cogito-machine with another id: nothing is done and it fails, naming the tag
    [Test]
    [Arguments(MachineAssignment.Provision)]
    [Arguments(MachineAssignment.Start)]
    [Arguments(MachineAssignment.Stop)]
    [Arguments(MachineAssignment.Deprovision)]
    [Arguments(MachineAssignment.Maintain)]
    [Arguments(MachineAssignment.Update)]
    [Arguments(MachineAssignment.Reboot)]
    public async Task AVmTaggedAsAnotherMachinesIsNeverTouchedByMachineWork(string action)
    {
        var another = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Machine, VmPower.Deallocated, tag: another);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Vm} in harnesses is tagged cogito-machine={another}, not machine {Assignments.Machine}'s: nothing was done.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
    }

    // Scenario: Maintain (configure before 1.12) on the machine's running VM
    [Test]
    public async Task MaintainRunsMachineConfigureOnTheMachinesVm()
    {
        this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Maintain, maintenance: "security"));

        await this.Provider().MaintainAsync(work, CancellationToken.None);

        var run = this.cloud.Runs.Single();
        await Assert.That(run.Name).IsEqualTo(Vm);
        await Assert.That(run.Parameters[RunCommandLauncher.ArgumentsParameter]).IsEqualTo("machine-configure --maintenance security");
        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Running, (string?)"Configuring the machine's updates: security.")]);
    }

    [Test]
    public async Task UpdateRunsMachineUpdateOnTheMachinesVm()
    {
        this.cloud.Add(Assignments.Machine);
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
        this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot));

        await this.Provider().RebootAsync(work, CancellationToken.None);

        await Assert.That(work.Reports).IsEquivalentTo([(MachinePhases.Rebooting, (string?)$"Restarting {Vm} through Azure; waiting up to 10 minutes for its agent.")]);
        await Assert.That(this.cloud.Restarted).IsEquivalentTo([Vm]);
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.cloud.Calls.LastIndexOf(nameof(IAzureCloud.AgentReadyAsync))).IsGreaterThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.RestartAsync)));
        await Assert.That(this.logger.Lines).Contains($"Information: Restarted {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope.");
    }

    [Test]
    public async Task AnAgentNotBackAfterTheRestartIsLoggedAndFailsNothing()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentReadyAfterRestart = false;

        await this.Pumped(this.Provider().RebootAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot)), CancellationToken.None));

        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm}'s VM agent did not report ready within 10 minutes of its restart", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(MachineAssignment.Maintain, nameof(VmPower.Deallocated))]
    [Arguments(MachineAssignment.Update, nameof(VmPower.Deallocated))]
    [Arguments(MachineAssignment.Reboot, nameof(VmPower.Deallocated))]
    [Arguments(MachineAssignment.Update, nameof(VmPower.Stopped))]
    public async Task UpkeepOfAStoppedMachineFailsAndStartsNothing(string action, string power)
    {
        this.cloud.Add(Assignments.Machine, Enum.Parse<VmPower>(power));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Vm} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.cloud.Restarted).IsEmpty();
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // R3: a held machine's VM is read with machine-status when it runs
    [Test]
    public async Task ARunningVmIsReadWithMachineStatusThroughRunCommand()
    {
        this.cloud.Add(Assignments.Machine);

        var status = await this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None);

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
        this.cloud.Add(Assignments.Machine, Enum.Parse<VmPower>(power));

        var status = await this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None);

        await Assert.That(status).IsNull();
        await Assert.That(this.cloud.Runs).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
    }

    [Test]
    public async Task AVmGoneOrWhoseAgentIsNotReadyIsNotRead()
    {
        await Assert.That(await this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None)).IsNull();

        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentReady = false;
        await Assert.That(await this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None)).IsNull();
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    [Test]
    public async Task AVmTaggedAsAnotherMachinesIsNotRead()
    {
        this.cloud.Add(Assignments.Machine, tag: Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None));
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // Scenario: An older Setup
    [Test]
    public async Task ASetupTooOldToKnowMachineStatusIsSaidSo()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Machine = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StatusAsync(Held(Assignments.Machine), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("too old to report the machine");
        await Assert.That(failed.Message).Contains("unknown target 'machine-status'");
    }

    // R8: a read of a machine waits for the action on it under way, and one of another machine doesn't
    [Test]
    public async Task AReadWaitsForTheActionOnItsMachineAlone()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Machine);
        this.cloud.Add(other);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var provider = this.Provider();
        this.vms.Holding = new TaskCompletionSource();

        var restart = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        await this.vms.Entered.Task;
        var read = Task.Run(() => provider.StatusAsync(Held(Assignments.Machine), CancellationToken.None));

        // a negative with no later signal (ADR-0380): a read held back leaves nothing to observe until the action lets go
        await Task.Delay(100);
        await Assert.That(this.Targets(Vm)).DoesNotContain("machine-status");

        this.vms.Holding.SetResult();
        await restart;
        await Assert.That(await read).IsNotNull();
        var targets = this.Targets(Vm);
        await Assert.That(targets.IndexOf("machine-status")).IsGreaterThan(targets.LastIndexOf("restart"));

        // with nothing holding it, another machine is read at once
        this.vms.Holding = null;
        await Assert.That(await provider.StatusAsync(Held(other), CancellationToken.None)).IsNotNull();
    }

    // Scenario: two harnesses on one machine and machine work on it, given at once, run one at a time on that machine
    [Test]
    public async Task HarnessWorkAndMachineWorkOnOneMachineNeverOverlap()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Gateways[(Vm, Assignments.Other)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var running = 0;
        var most = 0;
        this.cloud.Runner = run =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            Thread.Sleep(20);
            Interlocked.Decrement(ref running);
            return this.vms.Run(run);
        };

        var provider = this.Provider();
        var gate = new TaskCompletionSource();
        Task Later(Func<Task> act) => Task.Run(async () =>
        {
            await gate.Task;
            await act();
        });

        var all = new[]
        {
            Later(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None)),
            Later(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart, harness: Assignments.Other)), CancellationToken.None)),
            Later(() => provider.UpdateAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Update)), CancellationToken.None)),
            Later(async () => await provider.StatusAsync(Held(Assignments.Machine), CancellationToken.None)),
        };
        gate.SetResult();
        await Task.WhenAll(all);

        await Assert.That(most).IsEqualTo(1);
        await Assert.That(this.Targets(Vm)).Contains("machine-update");
        await Assert.That(this.Targets(Vm).Count(target => target == "restart")).IsEqualTo(2);
    }

    // R8: actions on different machines run at once.
    [Test]
    public async Task ActionsOnDifferentMachinesRunAtOnce()
    {
        var other = Guid.NewGuid().ToString("N");
        var both = new TaskCompletionSource();
        var waiting = 0;
        this.cloud.Runner = run =>
        {
            if (run.Script == RunCommandLauncher.Script && run.Parameters[RunCommandLauncher.ArgumentsParameter].StartsWith("restart ", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref waiting) == 2)
                {
                    both.SetResult();
                }

                // each waits until both are here: one action at a time would never get past this
                both.Task.Wait(TimeSpan.FromSeconds(10));
            }

            return this.vms.Run(run);
        };
        this.cloud.Add(Assignments.Machine);
        this.cloud.Add(other);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Gateways[($"machine-{other}", Assignments.Other)] = new GatewayStatus("1.2.0", "cogito2", true, true);

        var provider = this.Provider();
        var first = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        var second = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart, harness: Assignments.Other, machine: other)), CancellationToken.None));
        await Task.WhenAll(first, second);

        await Assert.That(both.Task.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    public async Task TheUserDataFetchesChecksAndPlacesSetupAndHoldsNoCredential()
    {
        var bundle = new WorkBundle("linux-x64", "https://releases.example/it's/echo.tar.gz", Assignments.Sha256("1.2.0", "linux-x64"));

        var script = MachineBootstrap.Render(bundle);

        await Assert.That(script).StartsWith("#!/bin/sh\n");
        await Assert.That(script).Contains("url='https://releases.example/it'\\''s/echo.tar.gz'");
        await Assert.That(script).Contains($"sha256={bundle.Sha256}");
        await Assert.That(script).Contains("sha256sum -c");
        await Assert.That(script).DoesNotContain("\r");
    }

    [Test]
    public async Task ItsTypesAreAzuresSizesOfTheRegion()
    {
        var types = await this.Provider().TypesAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(types.Select(type => type.Type)).IsEquivalentTo(["Standard_B2s", "Standard_D4s_v5", "Standard_D2ps_v5"]);
    }

    // Feature 0048, F3 (ADR-0065): an environment's location is the subscription, the resource group and the region's
    [Test]
    public async Task AnEnvironmentsLocationIsItsSubscriptionResourceGroupAndRegions()
    {
        var location = await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(location).IsEqualTo(Assignments.Location("westeurope"));
        await Assert.That(await this.Provider().LocationAsync(new ConfiguredEnvironment("northeurope", null, null, []), CancellationToken.None)).IsNotEqualTo(location);
        await Assert.That(this.cloud.Calls).IsEmpty();
    }

    private static void InterlockedMax(ref int most, int now)
    {
        int seen;
        while (now > (seen = Volatile.Read(ref most)) && Interlocked.CompareExchange(ref most, now, seen) != seen)
        {
        }
    }

    // A machine the supervisor holds, at the environment's location.
    private static Machine Held(string machine) => Machine.Of(machine, Assignments.Location("westeurope"));

    // Setup's targets run on a VM, in order.
    private List<string> Targets(string vm)
    {
        lock (this.vms.Targets)
        {
            return [.. this.vms.Targets.Where(target => target.Vm == vm).Select(target => target.Target)];
        }
    }

    // What each run command ran: the bootstrap's wait, the bundle script's action, or Setup's target.
    private List<string> Scripts()
    {
        lock (this.cloud.Runs)
        {
            return [.. this.cloud.Runs.Select(run =>
                run.Script == MachineBootstrap.ReadyScript ? "bootstrap"
                : run.Script == VmBundles.Script ? run.Parameters[VmBundles.ActionParameter]
                : run.Parameters[RunCommandLauncher.ArgumentsParameter].Split(' ')[0])];
        }
    }

    // Advances the fake time while the action waits on it (an agent), until it ends.
    private async Task Pumped(Task acting)
    {
        while (!acting.IsCompleted)
        {
            this.time.Advance(AzureProvider.AgentPoll);
            await Task.Delay(1);
        }

        await acting;
    }

    // A harness action on Assignments' machine, as the platform gives it.
    private Task Act(string action)
    {
        var provider = this.Provider();
        var work = new FakeWork(Assignments.Of(action));
        return action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Remove => provider.RemoveAsync(work, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
    }

    // A piece of machine work on Assignments' machine, as the platform gives it.
    private Task Work(string action)
    {
        var provider = this.Provider();
        var work = new FakeMachineWork(FakeMachineWork.Of(action));
        return action switch
        {
            MachineAssignment.Provision => provider.ProvisionAsync(work, CancellationToken.None),
            MachineAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            MachineAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            MachineAssignment.Deprovision => provider.DeprovisionAsync(work, CancellationToken.None),
            MachineAssignment.Maintain => provider.MaintainAsync(work, CancellationToken.None),
            MachineAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            MachineAssignment.Reboot => provider.RebootAsync(work, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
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
