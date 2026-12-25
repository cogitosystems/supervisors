namespace Cogito.Supervisor.Providers.Gcp.Tests;

// Feature 0088 R5 (ADR-0096, ADR-0097): a machine's logs are read over an SSH session of their own, with gcp's size; a
// VM not there, not running or publishing no host key is unreachable before a session is opened.
public sealed partial class GcpProviderTests
{
    [Test]
    public async Task LogsAreReadOverSshWithGcpsSize()
    {
        this.cloud.Add(Machine);

        var logs = await this.Provider().LatestAsync(Providers.Machine.Of(Machine, Assignments.Location), Assignments.Harness, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Single().Text).IsEqualTo("The store didn't open.");
        await Assert.That(this.ssh.Sessions.Single().Command).IsEqualTo(
            $"sudo -n {SetupActions.LauncherPath} logs --harness {Assignments.Harness} --latest --max-bytes 23000");
    }

    [Test]
    public async Task AStoppedOrMissingVmIsUnreachableWithNoSession()
    {
        var missing = await this.Provider().LatestAsync(Providers.Machine.Of(Machine, Assignments.Location), null, CancellationToken.None);
        this.cloud.Add(Machine, state: VmState.Stopped);
        var stopped = await this.Provider().LatestAsync(Providers.Machine.Of(Machine, Assignments.Location), null, CancellationToken.None);

        await Assert.That(missing.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(stopped.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task AMachineHeldAtALocationNoEnvironmentIsFailsItsRead()
    {
        this.cloud.Add(Machine);

        var logs = await this.Provider().LatestAsync(Providers.Machine.Of(Machine, Locations.OfScope("gcp", FakeGcpCloud.Number, "europe-west2")), null, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }
}
