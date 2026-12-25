namespace Cogito.Supervisor.Providers.Tests;

// Setup's targets as steps (feature 0087 R3, R6, R9, ADR-0092, ADR-0094): every launcher run within an attempt is a
// program step, named by the launcher's file name and target, its arguments without sealed values, never its standard
// input; a failed target is a failed step with its output, a launcher that throws a failed step with its message, and one
// that ran out of its time a timed_out step with what it wrote, failing the work with today's message.
public sealed class SetupActionsStepTests
{
    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly HeldKey StoreKey = new(Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()));

    private readonly FakeBundles bundles = new();
    private readonly ListLogger logger = new();

    [Test]
    public async Task ADeployReportsItsSetupTargetsAsNumberedSteps()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["status"] = new LauncherResult(0, "{\"exists\":false}");
        using var steps = new StepScopes();
        var actions = this.Actions(launcher);
        var work = new FakeWork(FakeWork.Deploy(Harness));

        var status = await actions.StatusAsync(Harness, CancellationToken.None);
        await actions.DeployAsync(work, status, CancellationToken.None, StoreKey);

        var recorded = steps.Steps;
        await Assert.That(recorded.Select(step => (step.Number, step.Name, step.Outcome, step.ExitCode))).IsEquivalentTo(
            [
                (1, "cogito-gateway-setup status", "done", (int?)0),
                (2, "cogito-gateway-setup install-key", "done", 0),
                (3, "cogito-gateway-setup install", "done", 0),
                (4, "cogito-gateway-setup status", "done", 0),
            ],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(recorded.All(step => step.Kind == "program" && step.Work == "harness" && step.Epoch == 3)).IsTrue();
        await Assert.That(recorded[0].Arguments).IsEqualTo($"--harness {Harness}");
        await Assert.That(recorded[2].Arguments).IsEqualTo($"--bundle /bundles/1.2.0.tar.gz --key - --store-key-sealed [sealed] --harness {Harness}");
    }

    [Test]
    public async Task AFailedInstallIsAFailedStepWithItsOutput()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["install"] = new LauncherResult(1, "Reading package lists...\nE: Unable to locate package podman");
        using var steps = new StepScopes();

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failed!.Message).StartsWith($"Setup's install for harness {Harness} exited with code 1: E: Unable to locate package podman");
        var install = steps.Steps.Single(step => step.Name == "cogito-gateway-setup install");
        await Assert.That(install.Outcome).IsEqualTo("failed");
        await Assert.That(install.ExitCode).IsEqualTo(1);
        await Assert.That(install.Output).Contains("E: Unable to locate package podman");
    }

    [Test]
    public async Task SealedValuesAndStandardInputAreNeverRecorded()
    {
        var launcher = new FakeLauncher(carriesSecretInput: false);
        using var steps = new StepScopes();

        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey);

        var install = steps.Steps.Single(step => step.Name == "cogito-gateway-setup install");
        await Assert.That(install.Arguments).Contains("--key-sealed [sealed]");
        await Assert.That(install.Arguments).Contains("--store-key-sealed [sealed]");
        await Assert.That(install.Arguments).DoesNotContain(launcher.Given("--key-sealed")!);
        await Assert.That(install.ToString()).DoesNotContain(FakeWork.Key);
    }

    // a held store key is redacted from what any step of the attempt writes
    [Test]
    public async Task AHeldStoreKeyIsRedactedFromTheAttemptsOutput()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["install"] = new LauncherResult(0, $"echoed {StoreKey.Value} by a program it ran");
        using var steps = new StepScopes();

        await this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None, StoreKey);

        var install = steps.Steps.Single(step => step.Name == "cogito-gateway-setup install");
        await Assert.That(install.Output).IsEqualTo("echoed [redacted] by a program it ran");
    }

    [Test]
    public async Task ALauncherThatRunsOutOfTimeKeepsWhatItRead()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["install"] = new LauncherResult(-1, "unpacking…", TimedOut: true);
        using var steps = new StepScopes();

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Actions(launcher).DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"Setup's install on the machine did not finish within {SetupActions.ChangeTimeout}.");
        var install = steps.Steps.Single(step => step.Name == "cogito-gateway-setup install");
        await Assert.That(install.Outcome).IsEqualTo("timed_out");
        await Assert.That(install.ExitCode).IsNull();
        await Assert.That(install.Output).IsEqualTo("unpacking…");
        await Assert.That(this.bundles.Deleted).IsNotEmpty();
    }

    [Test]
    public async Task AForksLauncherThatThrowsOnATimeoutStillWorks()
    {
        using var steps = new StepScopes();
        var actions = new SetupActions(new ThrowingLauncher(new WorkFailedException("timed out")), this.bundles, this.logger, "sudo refused it");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            actions.DeployAsync(new FakeWork(FakeWork.Deploy(Harness)), GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("timed out");
        var install = steps.Steps.Single();
        await Assert.That(install.Name).IsEqualTo("cogito-gateway-setup install");
        await Assert.That(install.Outcome).IsEqualTo("failed");
        await Assert.That(install.ExitCode).IsNull();
        await Assert.That(install.Output).IsEqualTo("timed out");
    }

    // a read outside an attempt, as the daily machine read makes, is no step
    [Test]
    public async Task AReadOutsideAnAttemptIsNotAStep()
    {
        var launcher = new FakeLauncher(carriesSecretInput: true);
        launcher.Answers["machine-status"] = new LauncherResult(0, "{\"os\":\"debian 13\"}");

        await this.Actions(launcher).RunMachineAsync("machine-status", [], SetupActions.ReadTimeout, CancellationToken.None);

        await Assert.That(StepScope.Current).IsNull();
        await Assert.That(launcher.Targets).IsEquivalentTo(["machine-status"]);
    }

    private SetupActions Actions(FakeLauncher launcher) => new(launcher, this.bundles, this.logger, "sudo refused it");

    private sealed class ThrowingLauncher(Exception exception) : ILauncher
    {
        public string Path => SetupActions.LauncherPath;

        public Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromException<LauncherResult>(exception);
    }
}
