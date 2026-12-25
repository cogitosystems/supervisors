using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

// The gcp provider's steps (feature 0087 R4, R5): each call that changes a machine is a cloud step, done or failed with
// the cloud's message; each fixed script a script step with its output.
public sealed partial class GcpProviderTests
{
    [Test]
    public async Task AFailedBootstrapIsReportedStepByStep()
    {
        this.ssh.Bootstrap = "failed: 1";
        this.ssh.BootstrapLog = "bootstrap: the bundle's SHA-256 is not the one asked for.\n";
        using var scope = StepScope.Open(StepScope.MachineWork, Guid.NewGuid().ToString("N"), 1, [], TimeProvider.System);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        var steps = new List<Step>();
        while (scope.Queue.TryRead(out var step))
        {
            steps.Add(step);
        }

        await Assert.That(steps.Select(step => (step.Kind, step.Name, step.Outcome))).IsEquivalentTo(
            [("cloud", "gcp make", "done"), ("script", "gcp bootstrap wait", "failed"), ("script", "gcp bootstrap log", "done"), ("cloud", "gcp delete", "done")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps[1].Output).IsEqualTo("failed: 1\n");
        await Assert.That(steps[2].Output).IsEqualTo(this.ssh.BootstrapLog);
    }

    // each zone tried is its own make, failed with the zone's refusal
    [Test]
    public async Task EachZoneTriedIsAMake()
    {
        this.cloud.OutOfCapacity.UnionWith(["europe-west6-a"]);
        this.cloud.Refusing["europe-west6-b"] = "QUOTA_EXCEEDED: Quota 'CPUS' exceeded. Limit: 8.0 in region europe-west6.";
        using var scope = StepScope.Open(StepScope.MachineWork, Guid.NewGuid().ToString("N"), 1, [], TimeProvider.System);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        var steps = new List<Step>();
        while (scope.Queue.TryRead(out var step))
        {
            steps.Add(step);
        }

        await Assert.That(steps.Select(step => (step.Name, step.Outcome))).IsEquivalentTo(
            [("gcp make", "failed"), ("gcp make", "failed")], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps[1].Output).Contains("QUOTA_EXCEEDED");
    }
}
