namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>
/// The launcher through SSM Run Command (R7, R10, ADR-0048, ADR-0056): one command per call, Setup and its arguments, and
/// nothing on its standard input; standard input, which Run Command would keep in its history, refused before sending; an
/// argument the shell wouldn't read as it is refused too.
/// </summary>
public sealed class RunCommandLauncherTests
{
    private readonly FakeAwsCloud cloud = new();
    private readonly ListLogger logger = new();

    [Test]
    public async Task ACallSendsSetupWithItsArgumentsAndNoInput()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.cloud.Runner = _ => new RunResult(0, "{\"installed\":null}", false);
        var launcher = new RunCommandLauncher(this.cloud, instance, this.logger);

        var result = await launcher.RunAsync(["status", "--harness", Assignments.Harness], null, SetupActions.ReadTimeout, CancellationToken.None);

        var sent = this.cloud.Sent.Single();
        await Assert.That(sent.InstanceId).IsEqualTo(instance.Id);
        await Assert.That(sent.Commands).IsEqualTo($"exec /usr/local/sbin/cogito-gateway-setup status --harness {Assignments.Harness} < /dev/null");
        await Assert.That(sent.Timeout).IsEqualTo(SetupActions.ReadTimeout);
        await Assert.That(result).IsEqualTo(new LauncherResult(0, "{\"installed\":null}"));
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Debug: The launcher's status on", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ItCarriesNoSecretInput() =>
        await Assert.That(((ILauncher)new RunCommandLauncher(this.cloud, this.cloud.Add(Assignments.Machine), this.logger)).CarriesSecretInput).IsFalse();

    [Test]
    public async Task StandardInputIsRefusedBeforeAnythingIsSent()
    {
        var launcher = new RunCommandLauncher(this.cloud, this.cloud.Add(Assignments.Machine), this.logger);

        var refused = await Assert.ThrowsAsync<WorkFailedException>(() =>
            launcher.RunAsync(["install", "--key", "-", "--harness", Assignments.Harness], FakeWork.Key, SetupActions.ChangeTimeout, CancellationToken.None));

        await Assert.That(refused!.Message).Contains("was given standard input, which SSM Run Command would keep");
        await Assert.That(refused.Message).DoesNotContain(FakeWork.Key);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    [Arguments("two words")]
    [Arguments("$(reboot)")]
    [Arguments("a;b")]
    [Arguments("quote'd")]
    [Arguments("pad=")]
    public async Task AnArgumentTheShellWouldNotReadAsItIsIsRefused(string argument)
    {
        var launcher = new RunCommandLauncher(this.cloud, this.cloud.Add(Assignments.Machine), this.logger);

        var refused = await Assert.ThrowsAsync<WorkFailedException>(() => launcher.RunAsync(["install", "--bundle", argument], null, SetupActions.ChangeTimeout, CancellationToken.None));

        await Assert.That(refused!.Message).Contains($"'{argument}'");
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    // A sealed value is base64url: letters, digits, '-' and '_'.
    [Test]
    public async Task ASealedValueIsPassed()
    {
        var launcher = new RunCommandLauncher(this.cloud, this.cloud.Add(Assignments.Machine), this.logger);

        await launcher.RunAsync(["install", "--key-sealed", "BHk-_0aZ09"], null, SetupActions.ChangeTimeout, CancellationToken.None);

        await Assert.That(this.cloud.Sent.Single().Commands).Contains("--key-sealed BHk-_0aZ09 <");
    }

    // feature 0087 R6, ADR-0094: a command that ran out of its time is returned with what it wrote, for SetupActions to
    // record and fail
    [Test]
    public async Task ACommandThatTimesOutIsReturnedWithWhatItWrote()
    {
        this.cloud.Runner = _ => new RunResult(-1, "unpacking", true, Cut: true);
        var launcher = new RunCommandLauncher(this.cloud, this.cloud.Add(Assignments.Machine), this.logger);

        var result = await launcher.RunAsync(["status"], null, SetupActions.ReadTimeout, CancellationToken.None);

        await Assert.That(result).IsEqualTo(new LauncherResult(-1, "unpacking", TimedOut: true, Cut: true));
    }

    [Test]
    public async Task AScriptsEnvironmentIsExportedQuotedBeforeIt()
    {
        var command = AwsScripts.Command("echo \"$A\"", new Dictionary<string, string> { ["A"] = "it's", ["BUNDLE_URL"] = "https://x/y" });

        await Assert.That(command).IsEqualTo("export A='it'\\''s'\nexport BUNDLE_URL='https://x/y'\necho \"$A\"");
    }
}
