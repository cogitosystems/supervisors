namespace Cogito.Supervisor.Providers.Tests;

// An attempt's step scope (feature 0087 R2, ADR-0092): ambient in its flow, numbering its steps from 1 in the order they
// end, redacting what it is given, and recording nothing when there is none or once it has ended.
public sealed class StepScopeTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    [Test]
    public async Task StepsAreNumberedFromOneInTheOrderTheyEnd()
    {
        using var steps = new StepScopes();

        Steps.Record(Entry("first"));
        await Task.Yield();
        Steps.Record(Entry("second"));

        var recorded = steps.Steps;
        await Assert.That(recorded.Select(step => (step.Number, step.Name))).IsEquivalentTo([(1, "first"), (2, "second")], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(recorded.All(step => step is { Work: "harness", Subject: StepScopes.Subject, Epoch: 3 })).IsTrue();
    }

    [Test]
    public async Task WithNoScopeNothingIsRecorded()
    {
        await Assert.That(StepScope.Current).IsNull();

        Steps.Record(Entry("nowhere"));
        Steps.Redact("a-secret-value");
        var result = await Steps.CloudAsync("azure make", null, () => Task.FromResult(7));

        await Assert.That(result).IsEqualTo(7);
    }

    // a scope opened in an attempt's flow is current in what it awaits, and in no other flow
    [Test]
    public async Task AScopeIsCurrentOnlyInItsAttemptsFlow()
    {
        StepScope? seen = null;
        StepScope? other = null;
        var opened = new TaskCompletionSource();
        var looked = new TaskCompletionSource();

        var attempt = Task.Run(async () =>
        {
            using var steps = new StepScopes();
            opened.SetResult();
            await looked.Task;
            seen = StepScope.Current;
        });
        var elsewhere = Task.Run(async () =>
        {
            await opened.Task;
            other = StepScope.Current;
            looked.SetResult();
        });

        await Task.WhenAll(attempt, elsewhere);
        await Assert.That(seen).IsNotNull();
        await Assert.That(other).IsNull();
    }

    [Test]
    public async Task ASubjectThatIsAGuidIsWrittenAsTheProtocolNamesIt()
    {
        using var scope = StepScope.Open(StepScope.MachineWork, "3F8E7D6C-5B4A-4938-8271-605F4E3D2C1B", 2, [], TimeProvider.System);

        await Assert.That(scope.Subject).IsEqualTo("3f8e7d6c5b4a49388271605f4e3d2c1b");
    }

    [Test]
    public async Task ValuesGivenAreRedactedAndShortOnesIgnored()
    {
        using var steps = new StepScopes("the-supervisors-own-key");
        Steps.Redact("connection-key-of-the-harness");
        Steps.Redact("short");

        Steps.Record(Entry("install", output: "the-supervisors-own-key connection-key-of-the-harness short", arguments: "--x connection-key-of-the-harness"));

        var step = steps.Steps.Single();
        await Assert.That(step.Output).IsEqualTo("[redacted] [redacted] short");
        await Assert.That(step.Arguments).IsEqualTo("--x [redacted]");
    }

    [Test]
    public async Task AnEndedScopeRecordsNothingAndIsNoLongerCurrent()
    {
        var steps = new StepScopes();
        Steps.Record(Entry("before"));
        steps.Dispose();
        Steps.Record(Entry("after"));

        await Assert.That(StepScope.Current).IsNull();
        await Assert.That(steps.Steps.Select(step => step.Name)).IsEquivalentTo(["before"]);
        await Assert.That(steps.Scope.Queue.Completion.IsCompleted).IsTrue();
        await Assert.That(steps.Scope.Ended.IsCompleted).IsTrue();
    }

    [Test]
    public async Task AFullQueueDropsTheStepAndCountsIt()
    {
        using var steps = new StepScopes();
        for (var index = 0; index < StepScope.Capacity + 2; index++)
        {
            Steps.Record(Entry($"step {index}"));
        }

        await Assert.That(steps.Scope.Dropped).IsEqualTo(2);
        await Assert.That(steps.Steps.Count).IsEqualTo(StepScope.Capacity);
    }

    [Test]
    public async Task ACloudCallIsDoneOrFailedWithItsMessage()
    {
        using var steps = new StepScopes();

        await Steps.CloudAsync("azure start", "machine-1", () => Task.CompletedTask);
        await Assert.ThrowsAsync<WorkFailedException>(() => Steps.CloudAsync("azure make", "machine-1 Standard_B2s westeurope", () => Task.FromException(new WorkFailedException("QuotaExceeded: standardBSFamily"))));

        var recorded = steps.Steps;
        await Assert.That(recorded.Select(step => (step.Kind, step.Name, step.Outcome, step.ExitCode, step.Output))).IsEquivalentTo(
            [("cloud", "azure start", "done", (int?)null, (string?)null), ("cloud", "azure make", "failed", null, "QuotaExceeded: standardBSFamily")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private static StepEntry Entry(string name, string? output = null, string? arguments = null) =>
        new(Steps.Program, name, arguments, At, At, Steps.Done, 0, output, false);
}
