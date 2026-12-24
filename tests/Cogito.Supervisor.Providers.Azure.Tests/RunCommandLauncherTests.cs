namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>The launcher through managed Run Command (R8): only the launcher, its arguments in SETUP_ARGS, the key only protected.</summary>
public sealed class RunCommandLauncherTests
{
    private readonly FakeAzureCloud cloud = new();
    private readonly ListLogger logger = new();

    [Test]
    public async Task TheKeyGoesOnlyInTheProtectedParameterAndTheArgumentsInSetupArgs()
    {
        this.cloud.Runner = _ => new RunResult(0, "installed", false);

        var result = await this.Launcher().RunAsync(["install", "--bundle", "/var/lib/cogito/bundles/a.tar.gz", "--key", "-", "--harness", Assignments.Harness], FakeWork.Key, SetupActions.ChangeTimeout, CancellationToken.None);

        var run = this.cloud.Runs.Single();
        await Assert.That(run.Name).IsEqualTo(Assignments.Vm);
        await Assert.That(run.Script).IsEqualTo(RunCommandLauncher.Script);
        await Assert.That(run.Parameters).IsEquivalentTo(
            new Dictionary<string, string> { ["SETUP_ARGS"] = $"install --bundle /var/lib/cogito/bundles/a.tar.gz --key - --harness {Assignments.Harness}" });
        await Assert.That(run.ProtectedParameters).IsEquivalentTo(new Dictionary<string, string> { ["SETUP_INPUT"] = FakeWork.Key });
        await Assert.That(run.Timeout).IsEqualTo(SetupActions.ChangeTimeout);
        await Assert.That(result).IsEqualTo(new LauncherResult(0, "installed"));

        // the key is in no parameter but the protected one, nor the script, nor the log
        await Assert.That(run.Script).DoesNotContain(FakeWork.Key);
        await Assert.That(run.Parameters.Values.Any(value => value.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Single()).StartsWith($"Debug: The launcher's install on {Assignments.Vm} exited with code 0 after ");
    }

    [Test]
    public async Task ACallWithNoInputHasNoProtectedParameter()
    {
        await this.Launcher().RunAsync(["status", "--harness", Assignments.Harness], null, SetupActions.ReadTimeout, CancellationToken.None);

        await Assert.That(this.cloud.Runs.Single().ProtectedParameters).IsEmpty();
    }

    [Test]
    public async Task TheScriptRunsOnlyTheLauncher()
    {
        await Assert.That(RunCommandLauncher.Script).Contains($"exec {SetupActions.LauncherPath} $SETUP_ARGS");
        await Assert.That(RunCommandLauncher.Script).DoesNotContain("\r");
    }

    [Test]
    public async Task ANonZeroExitIsSetupsToJudge()
    {
        this.cloud.Runner = _ => new RunResult(2, "refused: no such harness", false);

        var result = await this.Launcher().RunAsync(["start", "--harness", Assignments.Harness], null, SetupActions.ReadTimeout, CancellationToken.None);

        await Assert.That(result.ExitCode).IsEqualTo(2);
        await Assert.That(result.RefusedBySudo).IsFalse();
    }

    // feature 0087 R6, ADR-0094: a Run Command that ran out of its time is returned with what it wrote, for SetupActions to
    // record and fail; a stream Azure cut at its 4 KiB is said to be cut
    [Test]
    public async Task ARunCommandThatDoesNotFinishInItsTimeoutIsReturnedWithWhatItWrote()
    {
        this.cloud.Runner = _ => new RunResult(-1, "unpacking", true, Cut: true);

        var result = await this.Launcher().RunAsync(["start", "--harness", Assignments.Harness], null, SetupActions.ReadTimeout, CancellationToken.None);

        await Assert.That(result).IsEqualTo(new LauncherResult(-1, "unpacking", TimedOut: true, Cut: true));
    }

    [Test]
    [Arguments("two words")]
    [Arguments("$(reboot)")]
    [Arguments("*")]
    [Arguments("")]
    public async Task AnArgumentTheScriptCouldNotPassIntactRunsNothing(string argument)
    {
        await Assert.ThrowsAsync<WorkFailedException>(() => this.Launcher().RunAsync(["status", argument], null, SetupActions.ReadTimeout, CancellationToken.None));
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    private RunCommandLauncher Launcher() => new(this.cloud, Assignments.Vm, this.logger);
}
