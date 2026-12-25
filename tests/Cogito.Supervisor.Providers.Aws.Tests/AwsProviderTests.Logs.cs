namespace Cogito.Supervisor.Providers.Aws.Tests;

// Feature 0088 R5 (ADR-0096, ADR-0097): a machine's logs are read by an SSM command of their own, with aws's size; an
// instance not there, not running or whose agent isn't online is unreachable before anything is sent.
public sealed partial class AwsProviderTests
{
    [Test]
    public async Task LogsAreReadByAnSsmCommandWithAwssSize()
    {
        this.cloud.Add(Assignments.Machine);

        var logs = await this.Provider().LatestAsync(new Machine(Assignments.Machine, Assignments.Location("eu-west-1")), Assignments.Harness, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Single().Text).IsEqualTo("The store didn't open.");
        var sent = this.cloud.Sent.Single();
        await Assert.That(sent.Commands).Contains($"logs --harness {Assignments.Harness} --latest --max-bytes 23000");
        await Assert.That(sent.Timeout).IsEqualTo(SetupActions.LogsTimeout);
    }

    [Test]
    public async Task AStoppedOrMissingInstanceIsUnreachableWithNothingSent()
    {
        var stopped = Guid.NewGuid().ToString("N");
        this.cloud.Add(stopped, InstanceState.Stopped);
        var provider = this.Provider();
        var location = Assignments.Location("eu-west-1");

        var notRunning = await provider.LatestAsync(new Machine(stopped, location), null, CancellationToken.None);
        var missing = await provider.LatestAsync(new Machine(Guid.NewGuid().ToString("N"), location), null, CancellationToken.None);

        await Assert.That(notRunning.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(missing.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    public async Task AnInstanceWhoseAgentIsNotOnlineIsUnreachable()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentOnline = false;

        var logs = await this.Provider().LatestAsync(new Machine(Assignments.Machine, Assignments.Location("eu-west-1")), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }
}
