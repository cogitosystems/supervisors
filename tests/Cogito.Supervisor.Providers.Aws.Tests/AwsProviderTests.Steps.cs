using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Aws.Tests;

// The aws provider's steps (feature 0087 R4, R5): each call that changes a machine is a cloud step, done or failed with
// the cloud's message; each fixed script a script step with its output.
public sealed partial class AwsProviderTests
{
    [Test]
    public async Task AFailedBootstrapIsReportedStepByStep()
    {
        this.instances.Bootstrap = "failed: 1";
        this.instances.BootstrapLog = "bootstrap: the bundle's SHA-256 is not the one asked for.\n";
        using var scope = StepScope.Open(StepScope.MachineWork, Guid.NewGuid().ToString("N"), 1, [], TimeProvider.System);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        var steps = new List<Step>();
        while (scope.Queue.TryRead(out var step))
        {
            steps.Add(step);
        }

        await Assert.That(steps.Select(step => (step.Kind, step.Name, step.Outcome))).IsEquivalentTo(
            [("cloud", "aws make", "done"), ("script", "aws bootstrap wait", "failed"), ("script", "aws bootstrap log", "done"), ("cloud", "aws delete", "done")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps[1].Output).IsEqualTo("failed: 1\n");
        await Assert.That(steps[2].Output).IsEqualTo(this.instances.BootstrapLog);
    }
}
