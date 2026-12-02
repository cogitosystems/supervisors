using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Work;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary>
/// The <c>local</c> provider (feature 0171, R5 to R7) over a fake launcher, which keeps a machine's state as Setup's
/// <c>status</c> reports it and changes it as each target would, and fake releases: every row of R5's table, that the
/// connection key is fetched only for a machine that is not connected and goes to the launcher's standard input alone,
/// and its preflight.
/// </summary>
public sealed partial class LocalProviderTests : IDisposable
{
    private const string Releases = "https://releases.test/cogitosystems/releases";

    private const string Rid = "linux-arm64";

    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly string Other = Guid.NewGuid().ToString("N");

    private readonly string data = Path.Combine(Path.GetTempPath(), "cogito-local-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLauncher launcher;
    private readonly FakeReleases releases = new();
    private readonly ListLogger logger = new();

    public LocalProviderTests()
    {
        Directory.CreateDirectory(this.data);
        this.launcher = new FakeLauncher(Path.Combine(this.data, "cogito-gateway-setup"));
    }

    public void Dispose()
    {
        if (Directory.Exists(this.data))
        {
            Directory.Delete(this.data, recursive: true);
        }
    }

    [Test]
    public async Task AFirstDeployDownloadsTheBundleAndInstallsItWithTheKeyOnStandardInput()
    {
        this.launcher.ConnectsAs = Harness;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        var install = this.launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(this.releases.Requested).IsEquivalentTo([$"{Releases}/download/1.2.0/gateway-1.2.0-{Rid}.tar.gz"]);
        await Assert.That(work.KeysAsked).IsEqualTo(1);
        await Assert.That(install.Arguments).IsEquivalentTo(
            ["install", "--bundle", this.Downloaded("1.2.0"), "--key", "-"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(install.Input).IsEqualTo(FakeReporter.Key);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(work.Reports.Select(report => report.Message)).Contains("Downloading 1.2.0.");
        await Assert.That(work.Reports.Select(report => report.Message)).Contains("Installing 1.2.0.");

        // the bundle is not kept once installed, and the key is in no argument, file or log line
        await Assert.That(File.Exists(this.Downloaded("1.2.0"))).IsFalse();
        await Assert.That(this.launcher.Runs.SelectMany(run => run.Arguments).Any(argument => argument.Contains(FakeReporter.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeReporter.Key, StringComparison.Ordinal))).IsFalse();
        foreach (var file in Directory.EnumerateFiles(this.data, "*", SearchOption.AllDirectories))
        {
            await Assert.That(File.ReadAllText(file)).DoesNotContain(FakeReporter.Key);
        }
    }

    [Test]
    public async Task ADeployOfWhatIsThereReportsStartedAndDoesNothingElse()
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(this.releases.Requested).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task ARedeployOverItsOwnKeptDataNeedsNoKey()
    {
        this.launcher.Machine = new MachineStatus(null, null, true, Harness, false);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo(["install", "--bundle", this.Downloaded("1.2.0")], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Input).IsNull();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task ADeployOfAnotherVersionOverItsOwnInstallationUpgradesWithNoKey()
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.3.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "upgrade"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.launcher.Machine.Installed).IsEqualTo("1.3.0");
    }

    // Decision 6: a machine keeping another harness's data is purged before the new harness is deployed (#174).
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ADeployOverAnotherHarnessPurgesItFirst(bool named)
    {
        this.launcher.Machine = new MachineStatus(null, null, true, named ? Other : null, false);
        this.launcher.ConnectsAs = Harness;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "purge", "install"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.KeysAsked).IsEqualTo(1);
        await Assert.That(this.launcher.Runs[2].Input).IsEqualTo(FakeReporter.Key);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        var warning = this.logger.Lines.Single(line => line.StartsWith("Warning:", StringComparison.Ordinal));
        await Assert.That(warning).Contains(Harness);
        if (named)
        {
            await Assert.That(warning).Contains(Other);
        }
    }

    // The bundle is fetched before anything changes: a version this machine cannot have purges nobody's data.
    [Test]
    public async Task ABundleThatIsMissingLeavesAnotherHarnesssDataAlone()
    {
        this.launcher.Machine = new MachineStatus(null, null, true, Other, false);
        this.releases.Missing = true;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(this.launcher.Machine.Harness).IsEqualTo(Other);
    }

    [Test]
    public async Task ADeployOfADisabledHarnessInstallsItThenStopsIt()
    {
        this.launcher.ConnectsAs = Harness;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0", run: "stopped"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
        await Assert.That(this.launcher.Machine.Active).IsFalse();
    }

    [Test]
    public async Task AnUpdateDownloadsTheVersionUpgradesAndStarts()
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Update, version: "1.3.0"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.releases.Requested).IsEquivalentTo([$"{Releases}/download/1.3.0/gateway-1.3.0-{Rid}.tar.gz"]);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "upgrade", "start"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.launcher.Runs[1].Arguments).IsEquivalentTo(["upgrade", "--bundle", this.Downloaded("1.3.0")], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(File.Exists(this.Downloaded("1.3.0"))).IsFalse();
    }

    [Test]
    public async Task AnUpdateOfAStoppedHarnessLeavesItStopped()
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, false);
        var work = new FakeReporter(Assignment(WorkAssignment.Update, version: "1.2.0", run: "stopped"));

        await this.Provider().UpdateAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.releases.Requested).IsEmpty();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    [Arguments(WorkAssignment.Deploy)]
    [Arguments(WorkAssignment.Update)]
    public async Task WithNoVersionCurrentItFails(string action)
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(action, version: null));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.ActAsync(work));

        await Assert.That(failure!.Message).Contains("No version is current");
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    [Test]
    public async Task ABundleTheReleaseDoesNotHaveFailsNamingItsAddressAndTheStatus()
    {
        this.releases.Missing = true;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains($"{Releases}/download/1.2.0/gateway-1.2.0-{Rid}.tar.gz");
        await Assert.That(failure.Message).Contains("404");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    [Test]
    public async Task SetupRefusingTheBundleFailsWithItsLastLine()
    {
        this.launcher.Failing["install"] = new LauncherResult(2, "ok: Linux\nerror: The bundle's signature is not one of the keys this Setup holds.");
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("exited with code 2: error: The bundle's signature is not one of the keys this Setup holds.");

        // the refused download is not kept, so that the next attempt fetches it afresh
        await Assert.That(File.Exists(this.Downloaded("1.2.0"))).IsFalse();
    }

    [Test]
    [Arguments(1, "sudo: a password is required")]
    [Arguments(LauncherResult.NotFound, "sudo: No such file or directory")]
    public async Task SudoRefusingTheLauncherFailsSayingToReinstall(int exitCode, string said)
    {
        this.launcher.Failing["status"] = new LauncherResult(exitCode, said);
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("reinstall the supervisor, which writes its sudoers rule");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
    }

    [Test]
    [Arguments(WorkAssignment.Stop, "stop", WorkPhases.Stopped)]
    [Arguments(WorkAssignment.Start, "start", WorkPhases.Started)]
    [Arguments(WorkAssignment.Restart, "restart", WorkPhases.Started)]
    public async Task StopStartAndRestartRunTheirTarget(string action, string target, string phase)
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(action, version: "1.2.0", run: action == WorkAssignment.Stop ? "stopped" : "running"));

        await this.ActAsync(work);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", target], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(phase);
    }

    [Test]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Stop)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Update)]
    public async Task AnActionForAHarnessTheMachineDoesNotHoldFailsNamingWhatItHolds(string action)
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Other, true);
        var work = new FakeReporter(Assignment(action, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.ActAsync(work));

        await Assert.That(failure!.Message).Contains($"holds harness {Other} at version 1.2.0, not harness {Harness}");
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    [Test]
    [Arguments(true, "uninstall")]
    [Arguments(false, "purge")]
    public async Task ARemovalUninstallsOrPurges(bool keepData, string target)
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var work = new FakeReporter(Assignment(WorkAssignment.Remove, keepData: keepData, run: "absent"));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", target], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Gone);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ARemovalOfAHarnessThatIsNotThereRunsNothingButStatus(bool another)
    {
        if (another)
        {
            this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Other, true);
        }

        var work = new FakeReporter(Assignment(WorkAssignment.Remove, keepData: false, run: "absent"));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(work.Reports.Single().Message).Contains($"Nothing of harness {Harness}");
    }

    [Test]
    public async Task ReleasesInAFolderAreInstalledFromItAndKept()
    {
        var folder = Directory.CreateDirectory(Path.Combine(this.data, "released")).FullName;
        var bundle = Path.Combine(folder, $"gateway-1.2.0-{Rid}.tar.gz");
        await File.WriteAllBytesAsync(bundle, [1, 2, 3]);
        this.launcher.ConnectsAs = Harness;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider(folder).DeployAsync(work, CancellationToken.None);

        await Assert.That(this.releases.Requested).IsEmpty();
        await Assert.That(this.launcher.Runs.Single(run => run.Arguments[0] == "install").Arguments[2]).IsEqualTo(bundle);
        await Assert.That(File.Exists(bundle)).IsTrue();
    }

    [Test]
    public async Task ADownloadAlreadyThereIsUsedAgain()
    {
        var path = this.Downloaded("1.2.0");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [9, 9, 9]);
        this.launcher.ConnectsAs = Harness;

        await this.Provider().DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.releases.Requested).IsEmpty();
    }

    [Test]
    public async Task AVersionThatIsNotOneIsRefusedBeforeAnythingIsFetched()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "../1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("is not a version");
        await Assert.That(this.releases.Requested).IsEmpty();
    }

    [Test]
    public async Task OneActionRunsAtATime()
    {
        this.launcher.Machine = new MachineStatus("1.2.0", "cogito2", true, Harness, true);
        var provider = this.Provider();
        this.launcher.Holding = new TaskCompletionSource();

        var restart = provider.RestartAsync(new FakeReporter(Assignment(WorkAssignment.Restart, version: "1.2.0")), CancellationToken.None);
        await this.launcher.Entered.Task;
        var stop = provider.StopAsync(new FakeReporter(Assignment(WorkAssignment.Stop, version: "1.2.0", run: "stopped")), CancellationToken.None);

        // a negative with no later signal (ADR-0380): a stop held back leaves nothing to observe until the restart lets go
        await Task.Delay(100);

        // the stop has not even asked the machine while the restart holds it
        await Assert.That(this.launcher.Targets.Count(target => target == "status")).IsEqualTo(1);

        this.launcher.Holding.SetResult();
        await Task.WhenAll(restart, stop);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "restart", "status", "stop"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThePreflightPassesWhenSudoRunsTheChecksAndTheReleasesAnswer()
    {
        var checks = await this.Provider().PreflightAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo([LocalProvider.SetupCheck, LocalProvider.ReleasesCheck], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["check"]);
        await Assert.That(this.releases.Heads).IsEqualTo(1);
    }

    [Test]
    public async Task WithNoSudoersRuleSetupFailsSayingSo()
    {
        this.launcher.Failing["check"] = new LauncherResult(1, "sudo: a password is required");

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).IsEqualTo(LocalProvider.SudoRefused);
    }

    [Test]
    public async Task ACheckThatFailsCarriesItsFailingLines()
    {
        this.launcher.Failing["check"] = new LauncherResult(2, "ok: Linux\nfailed: running as root\nok: systemd 250 or later (this is 257)\nerror: check failed: 1 of this machine's requirements is not met.");

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("failed: running as root");
        await Assert.That(setup.Message).DoesNotContain("ok: Linux");
    }

    [Test]
    public async Task WithNoLauncherSetupFailsWithoutRunningSudo()
    {
        File.Delete(this.launcher.Path);

        var setup = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("There is no launcher");
        await Assert.That(this.launcher.Runs).IsEmpty();
    }

    [Test]
    public async Task OnAMachineWithNoBundleSetupFails()
    {
        var provider = new LocalProvider(
            this.launcher,
            new Bundles(Releases, this.data, new HttpClient(this.releases), NullLogger<Bundles>.Instance, Bundles.RidOf(linux: false, System.Runtime.InteropServices.Architecture.X64)),
            this.logger,
            new HttpClient(this.releases));

        var setup = (await provider.PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("Linux, x64 or arm64");
        await Assert.That(Bundles.RidOf(linux: true, System.Runtime.InteropServices.Architecture.Arm64)).IsEqualTo("linux-arm64");
        await Assert.That(Bundles.RidOf(linux: true, System.Runtime.InteropServices.Architecture.X64)).IsEqualTo("linux-x64");
        await Assert.That(Bundles.RidOf(linux: true, System.Runtime.InteropServices.Architecture.Arm)).IsNull();
    }

    [Test]
    public async Task ReleasesThatDoNotAnswerWithinTenSecondsFail()
    {
        this.releases.Hangs = true;

        var check = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.ReleasesCheck);

        await Assert.That(check.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(check.Message).Contains("could not be reached within 10 s");
    }

    [Test]
    public async Task ReleasesThatFailOrAFolderThatIsNotThereFail()
    {
        this.releases.Status = HttpStatusCode.BadGateway;

        var answered = (await this.Provider().PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.ReleasesCheck);
        var folder = (await this.Provider(Path.Combine(this.data, "nowhere")).PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.ReleasesCheck);

        await Assert.That(answered.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(answered.Message).Contains("502");
        await Assert.That(folder.Status).IsEqualTo(PreflightStatus.Failed);
    }

    [Test]
    public async Task StatusIsReadSnakeCaseAndAFieldItDoesNotKnowIsIgnored()
    {
        var status = MachineStatus.Parse(["ok: something", """{"installed":"1.2.0","key_source":"cogito2","connected":true,"harness":"abc","active":false,"later":1}"""]);

        await Assert.That(status).IsEqualTo(new MachineStatus("1.2.0", "cogito2", true, "abc", false));
        await Assert.That(MachineStatus.Parse(["nothing to read"])).IsNull();
    }

    private static WorkAssignment Assignment(string action, string? version = "1.2.0", string run = "running", bool keepData = true) =>
        new(Harness, 1, DateTimeOffset.UtcNow.AddMinutes(5), action, keepData, version, new WorkTarget(1, run));

    private string Downloaded(string version) => Path.Combine(this.data, "bundles", $"gateway-{version}-{Rid}.tar.gz");

    private LocalProvider Provider(string releases = Releases) =>
        new(this.launcher, new Bundles(releases, this.data, new HttpClient(this.releases), NullLogger<Bundles>.Instance, Rid), this.logger, new HttpClient(this.releases));

    private Task ActAsync(FakeReporter work)
    {
        var provider = this.Provider();
        return work.Assignment.Action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            _ => provider.RemoveAsync(work, CancellationToken.None),
        };
    }

    /// <summary>
    /// The launcher over a machine: <c>status</c> answers <see cref="Machine"/>, and each other target changes it as Setup
    /// would. A target in <see cref="Failing"/> answers that instead. Its path is a real file, as the preflight looks for one.
    /// </summary>
    private sealed partial class FakeLauncher : ILauncher
    {
        public FakeLauncher(string path)
        {
            this.Path = path;
            File.WriteAllText(path, "setup");
        }

        public string Path { get; }

        public MachineStatus Machine { get; set; } = MachineStatus.Nothing;

        /// <summary>The harness an install with a connection key connects the machine as.</summary>
        public string? ConnectsAs { get; set; }

        public Dictionary<string, LauncherResult> Failing { get; } = new(StringComparer.Ordinal);

        public List<(IReadOnlyList<string> Arguments, string? Input)> Runs { get; } = [];

        public IReadOnlyList<string> Targets => [.. this.Runs.Select(run => run.Arguments[0])];

        /// <summary>When set, a target other than <c>status</c> waits for it, having said so on <see cref="Entered"/>.</summary>
        public TaskCompletionSource? Holding { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (this.Runs)
            {
                this.Runs.Add(([.. arguments], standardInput));
            }

            var target = arguments[0];
            if (target != "status" && this.Holding is { } holding)
            {
                this.Entered.TrySetResult();
                await holding.Task;
            }

            if (this.Failing.TryGetValue(target, out var failing))
            {
                return failing;
            }

            var machine = this.Machine;
            switch (target)
            {
                case "status":
                    return new LauncherResult(0, JsonSerializer.Serialize(machine, MachineStatusJsonContext.Default.MachineStatus));
                case "check":
                    return new LauncherResult(0, "ok: Linux\nok: running as root");
                case "install":
                    var installed = VersionOf(arguments[2]);
                    if (arguments.Contains("--key"))
                    {
                        this.Machine = new MachineStatus(installed, "cogito2", true, this.ConnectsAs, true);
                    }
                    else if (!machine.Connected)
                    {
                        return new LauncherResult(2, "error: not connected: pass --key - and the harness's connection key on standard input.");
                    }
                    else
                    {
                        this.Machine = machine with { Installed = installed, KeySource = "cogito2", Active = true };
                    }

                    break;
                case "upgrade":
                    if (machine.Installed is null)
                    {
                        return new LauncherResult(2, "error: not installed: there is nothing to upgrade.");
                    }

                    this.Machine = machine with { Installed = VersionOf(arguments[2]), Active = true };
                    break;
                case "start" or "restart":
                    this.Machine = machine with { Active = true };
                    break;
                case "stop":
                    this.Machine = machine with { Active = false };
                    break;
                case "uninstall":
                    this.Machine = machine with { Installed = null, KeySource = null, Active = false };
                    break;
                case "purge":
                    this.Machine = MachineStatus.Nothing;
                    break;
            }

            return new LauncherResult(0, $"{target}d (1 changed)");
        }

        private static string VersionOf(string bundle) => BundleName().Match(System.IO.Path.GetFileName(bundle)).Groups[1].Value;

        [GeneratedRegex(@"^gateway-(.+)-linux-(x64|arm64)\.tar\.gz$")]
        private static partial Regex BundleName();
    }

    /// <summary>The releases: a bundle for every version and the test's machine, unless one is missing; and a <c>HEAD</c> answered.</summary>
    private sealed class FakeReleases : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        public int Heads { get; private set; }

        public bool Missing { get; set; }

        public bool Hangs { get; set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                this.Heads++;
                if (this.Hangs)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return new HttpResponseMessage(this.Status);
            }

            lock (this.Requested)
            {
                this.Requested.Add(request.RequestUri!.AbsoluteUri);
            }

            return this.Missing
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "Not Found" }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x1f, 0x8b, 1, 2, 3]) };
        }
    }

    /// <summary>What the provider logged, a line a record, its level first.</summary>
    private sealed class ListLogger : ILogger<LocalProvider>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (this.Lines)
            {
                this.Lines.Add($"{logLevel}: {formatter(state, exception)}");
            }
        }
    }
}
