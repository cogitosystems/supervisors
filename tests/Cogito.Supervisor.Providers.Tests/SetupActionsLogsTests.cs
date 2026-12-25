using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Providers.Tests;

// Setup's logs --latest read through the launcher (feature 0088 R5, R6, ADR-0096 to ADR-0098): its arguments, never a
// step, and each way it can end an outcome.
public sealed class SetupActionsLogsTests
{
    private const string Harness = "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d";

    private readonly FakeLauncher launcher = new(carriesSecretInput: true);

    [Test]
    public async Task AHarnesssLogsAreReadWithItsIdAndTheSize()
    {
        this.Answer(0, $"Reading.\n{MachineLogsLine.Encode(MachineLogsLineTests.Json)}\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(
            ["logs", "--harness", Harness, "--latest", "--max-bytes", "23000"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs.Single().Input).IsNull();
        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Count).IsEqualTo(2);
    }

    [Test]
    public async Task TheMachinesLogsNameNoHarness()
    {
        this.Answer(0, MachineLogsLine.Encode(MachineLogsLineTests.Json));

        await this.Actions().LatestLogsAsync(null, 4_000, CancellationToken.None);

        await Assert.That(this.launcher.Runs.Single().Arguments).IsEquivalentTo(
            ["logs", "--latest", "--max-bytes", "4000"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // a read outside an attempt, and inside one too, is no step: it isn't work
    [Test]
    public async Task AReadIsNeverAStep()
    {
        this.Answer(0, MachineLogsLine.Encode(MachineLogsLineTests.Json));
        using var scope = StepScope.Open("harness", Harness, 1, [], TimeProvider.System);

        await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(scope.Recorded).IsEqualTo(0);
    }

    [Test]
    public async Task ASetupBeforeItIsTooOld()
    {
        this.Answer(2, "error: unknown target 'logs'.\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.TooOld);
        await Assert.That(logs.Message).IsEqualTo("error: unknown target 'logs'.");
    }

    [Test]
    public async Task LocalsLauncherBeforeAnyBundleIsAFailureNotTooOld()
    {
        this.Answer(2, "cogito-launcher: no harness bundle has been run on this machine yet\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(logs.Message).IsEqualTo("cogito-launcher: no harness bundle has been run on this machine yet");
    }

    [Test]
    public async Task AFailureSaysSetupsLastLine()
    {
        this.Answer(1, "Reading.\nerror: journalctl could not be run.\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(logs.Message!).Contains("error: journalctl could not be run.");
    }

    [Test]
    public async Task AReadThatRunsOutOfItsMinuteIsUnreachable()
    {
        this.launcher.Answers["logs"] = new LauncherResult(-1, "Reading.", TimedOut: true);

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
    }

    [Test]
    public async Task AChannelThatRefusesIsUnreachable()
    {
        var logs = await new SetupActions(new RefusingLauncher(), new FakeBundles(), NullLogger.Instance, "sudo refused it")
            .LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Unreachable);
        await Assert.That(logs.Message).IsEqualTo("Azure refused to run the command.");
    }

    [Test]
    public async Task ARefusalBySudoIsAFailureWithTheRemedy()
    {
        this.Answer(1, "sudo: a password is required\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(logs.Message).IsEqualTo("sudo refused it");
    }

    [Test]
    public async Task AnUndecodableLastLineIsAFailure()
    {
        this.Answer(0, "Reading.\nAAAA\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
        await Assert.That(logs.Message!).Contains("couldn't be decoded");
    }

    [Test]
    public async Task NoLineToDecodeIsAFailure()
    {
        this.Answer(0, "Reading.\nNothing to say.\n");

        var logs = await this.Actions().LatestLogsAsync(Harness, 23_000, CancellationToken.None);

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Failed);
    }

    private void Answer(int exitCode, string output) => this.launcher.Answers["logs"] = new LauncherResult(exitCode, output);

    private SetupActions Actions() => new(this.launcher, new FakeBundles(), NullLogger.Instance, "sudo refused it");

    private sealed class RefusingLauncher : ILauncher
    {
        public string Path => SetupActions.LauncherPath;

        public Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken) =>
            throw new WorkFailedException("Azure refused to run the command.");
    }
}
