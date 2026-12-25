namespace Cogito.Supervisor.Providers.Azure.Tests;

// The azure provider's steps (feature 0087 R4, R5): each call to Azure that changes a VM is a cloud step, done or failed
// with Azure's message; each fixed script a script step with its output.
public sealed partial class AzureProviderTests
{
    [Test]
    public async Task AFailedBootstrapIsReportedStepByStep()
    {
        this.vms.Bootstrap = "failed: 1";
        this.vms.BootstrapLog = "bootstrap: the bundle's SHA-256 is not the one asked for.\n";
        using var scope = StepScope.Open(StepScope.MachineWork, Assignments.Machine, 1, [], TimeProvider.System);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        var steps = Drain(scope);
        await Assert.That(steps.Select(step => (step.Kind, step.Name, step.Outcome))).IsEquivalentTo(
            [("cloud", "azure make", "done"), ("script", "azure bootstrap wait", "failed"), ("script", "azure bootstrap log", "done"), ("cloud", "azure delete", "done")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps[0].Arguments).IsEqualTo($"{Vm} Standard_B2s westeurope");
        await Assert.That(steps[1].Output).IsEqualTo("failed: 1\n");
        await Assert.That(steps[2].Output).IsEqualTo(this.vms.BootstrapLog);
        await Assert.That(steps.Select(step => step.Number)).IsEquivalentTo([1, 2, 3, 4], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task AMakeAzureRefusesIsAFailedStepWithItsMessage()
    {
        this.cloud.CreateFailure = new WorkFailedException("Azure refused: SkuNotAvailable: The requested VM size Standard_B2s is currently not available in location 'westeurope'.");
        using var scope = StepScope.Open(StepScope.MachineWork, Assignments.Machine, 1, [], TimeProvider.System);

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        var make = Drain(scope).Single();
        await Assert.That(make.Name).IsEqualTo("azure make");
        await Assert.That(make.Outcome).IsEqualTo("failed");
        await Assert.That(make.ExitCode).IsNull();
        await Assert.That(make.Output).StartsWith("Azure refused: SkuNotAvailable");
    }

    private static List<Step> Drain(StepScope scope)
    {
        var steps = new List<Step>();
        while (scope.Queue.TryRead(out var step))
        {
            steps.Add(step);
        }

        return steps;
    }
}
