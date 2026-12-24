namespace Cogito.Supervisor.Providers.Azure.Tests;

// Feature 0088 R5 (ADR-0096, ADR-0097): a machine's logs are read through Run Command on cogito-logs, beside work on
// cogito-setup and never under the machine's lock, with Azure's size; a VM not there, not running or not ready is
// unreachable before anything runs.
public sealed partial class AzureProviderTests
{
    [Test]
    public async Task LogsAreReadOnTheirOwnRunCommandWithAzuresSize()
    {
        this.cloud.Add(Assignments.Machine);

        var logs = await this.Provider().LatestAsync(Held(Assignments.Machine), Assignments.Harness, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Single().Text).IsEqualTo("The store didn't open.");
        var read = this.cloud.Runs.Single();
        await Assert.That(read.RunCommand).IsEqualTo(ArmAzureCloud.LogsRunCommandName);
        await Assert.That(read.Parameters[RunCommandLauncher.ArgumentsParameter]).IsEqualTo($"logs --harness {Assignments.Harness} --latest --max-bytes 4000");
        await Assert.That(read.Timeout).IsEqualTo(SetupActions.LogsTimeout);
    }

    // Scenario: Azure reads on its own run command, beside an install still running on cogito-setup
    [Test]
    public async Task AReadRunsBesideWorkOnCogitoSetupAndLeavesItAlone()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var provider = this.Provider();
        this.vms.Holding = new TaskCompletionSource();
        var restart = Task.Run(() => provider.RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));
        await this.vms.Entered.Task;

        var logs = await provider.LatestAsync(Held(Assignments.Machine), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(restart.IsCompleted).IsFalse();
        this.vms.Holding.SetResult();
        await restart;
        List<RunCall> runs;
        lock (this.cloud.Runs)
        {
            runs = [.. this.cloud.Runs];
        }

        await Assert.That(runs.Where(run => run.RunCommand == ArmAzureCloud.LogsRunCommandName).Select(run => run.Parameters[RunCommandLauncher.ArgumentsParameter]))
            .IsEquivalentTo(["logs --latest --max-bytes 4000"]);
        await Assert.That(runs.Where(run => run.Parameters.GetValueOrDefault(RunCommandLauncher.ArgumentsParameter) is { } arguments && !arguments.StartsWith("logs", StringComparison.Ordinal))
            .All(run => run.RunCommand == ArmAzureCloud.RunCommandName)).IsTrue();
    }

    [Test]
    [Arguments(nameof(VmPower.Deallocated))]
    [Arguments(nameof(VmPower.Stopped))]
    public async Task AVmNotRunningIsUnreachableWithNothingRun(string power)
    {
        this.cloud.Add(Assignments.Machine, Enum.Parse<VmPower>(power));

        var logs = await this.Provider().LatestAsync(Held(Assignments.Machine), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    [Test]
    public async Task NoVmOrOneWhoseAgentIsNotReadyIsUnreachable()
    {
        await Assert.That((await this.Provider().LatestAsync(Held(Assignments.Machine), null, CancellationToken.None)).Outcome).IsEqualTo(LogsOutcomes.Unreachable);

        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentReady = false;
        await Assert.That((await this.Provider().LatestAsync(Held(Assignments.Machine), null, CancellationToken.None)).Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    [Test]
    public async Task AVmTaggedAsAnotherMachinesLogsAreNotRead()
    {
        this.cloud.Add(Assignments.Machine, tag: Guid.NewGuid().ToString("N"));

        var logs = await this.Provider().LatestAsync(Held(Assignments.Machine), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(this.cloud.Runs).IsEmpty();
    }
}
