namespace Cogito.Supervisor.Providers.Tests;

/// <summary>
/// Feature 0040, R6 (ADR-0062): a bundle whose manifest states no launcher contract of this supervisor's major fails the
/// action by name before the launcher is run, and is deleted; one stating the major, or none, is driven as before.
/// </summary>
public sealed class LauncherContractTests
{
    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly GatewayStatus Running = new("1.2.0", "systemd", true, true);

    private readonly FakeBundles bundles = new();
    private readonly FakeLauncher launcher = new(carriesSecretInput: true);

    [Test]
    public async Task TheSupervisorSpeaksTheContractVersionsJsonNames()
    {
        await Assert.That(SetupActions.LauncherContract).IsEqualTo("2.5");
    }

    // Scenario: a Setup of another major
    [Test]
    public async Task ADeployOfAReleaseWhoseSetupSpeaksAnotherMajorFailsByNameAndRunsNothing()
    {
        this.bundles.LauncherContracts = ["3.0"];
        var work = new FakeWork(FakeWork.Deploy(Harness, "1.4.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Actions().DeployAsync(work, GatewayStatus.Nothing, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo(
            "Harness release echo 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.5: a supervisor release that speaks 3 installs it.");
        await Assert.That(this.launcher.Runs).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.bundles.Deleted).IsEquivalentTo(["/bundles/1.4.0.tar.gz"]);
    }

    [Test]
    public async Task AnUpgradeAndAnUpdateOfSuchAReleaseFailTheSame()
    {
        this.bundles.LauncherContracts = ["3.0"];

        var deploy = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Actions().DeployAsync(new FakeWork(FakeWork.Deploy(Harness, "1.4.0")), Running, CancellationToken.None));
        var update = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Actions().UpdateAsync(new FakeWork(FakeWork.Deploy(Harness, "1.4.0")), Running, CancellationToken.None));

        await Assert.That(deploy!.Message).Contains("speaks launcher contract 3.0");
        await Assert.That(update!.Message).Contains("speaks launcher contract 3.0");
        await Assert.That(this.launcher.Runs).IsEmpty();
        await Assert.That(this.bundles.Deleted).Count().IsEqualTo(2);
    }

    // Scenario: a Setup stating two majors, and one stating none
    [Test]
    [Arguments("2.6 3.0")]
    [Arguments("2.4")]
    [Arguments(null)]
    public async Task AReleaseWhoseSetupStatesTheMajorOrNoneIsInstalled(string? contracts)
    {
        this.bundles.LauncherContracts = contracts?.Split(' ');

        await this.Actions().DeployAsync(new FakeWork(FakeWork.Deploy(Harness, "1.4.0")), GatewayStatus.Nothing, CancellationToken.None);

        await Assert.That(this.launcher.Targets).Contains("install");
    }

    // Scenario: no resident: the launcher's own refusal of a machine target is said as it is
    [Test]
    public async Task ALaunchersOwnRefusalOfAMachineTargetIsSaidAsItIs()
    {
        var refusing = new RefusingLauncher("cogito-launcher: no harness bundle has been run on this machine yet, so there is no Setup to run machine-status with: deploying a harness brings one.");

        var failure = await Assert.ThrowsAsync<WorkFailedException>(
            () => new SetupActions(refusing, this.bundles, new ListLogger(), "sudo refused it").MachineStatusAsync(CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo(
            "The launcher refused machine-status: no harness bundle has been run on this machine yet, so there is no Setup to run machine-status with: deploying a harness brings one.");
    }

    private SetupActions Actions() => new(this.launcher, this.bundles, new ListLogger(), "sudo refused it");

    // A launcher that refuses every run with one line.
    private sealed class RefusingLauncher(string line) : ILauncher
    {
        public bool CarriesSecretInput => true;

        public string Path => "/usr/local/sbin/cogito-launcher";

        public Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(new LauncherResult(2, line));
    }
}
