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
/// <c>status</c> reports it and changes it as each target would, and a fake download host: every row of R5's table, that
/// the connection key is fetched only for a machine that is not connected and goes to the launcher's standard input alone,
/// its preflight; and that it deploys the assignment's bundle, deleted once used (#7, R1 to R3).
/// </summary>
public sealed partial class LocalProviderTests : IDisposable
{
    private const string Rid = "linux-x64";

    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private static readonly string Other = Guid.NewGuid().ToString("N");

    private readonly string data = Path.Combine(Path.GetTempPath(), "cogito-local-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLauncher launcher;
    private readonly FakeDownloads downloads = new();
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

    // #7, R1: of the release's bundles for linux-x64 and linux-arm64, a linux-x64 machine downloads its own, and Setup is
    // run with that file.
    [Test]
    public async Task AFirstDeployDownloadsTheAssignmentsBundleAndInstallsItWithTheKeyOnStandardInput()
    {
        this.launcher.ConnectsAs = Harness;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        var install = this.launcher.Runs.Single(run => run.Arguments[0] == "install");
        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.2.0", Rid)]);
        await Assert.That(this.launcher.Given).IsEquivalentTo([$"echo-1.2.0-{Rid}.tar.gz"]);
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
        await Assert.That(this.downloads.Requested).IsEmpty();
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
        this.downloads.Missing = true;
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

        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.3.0", Rid)]);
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
        await Assert.That(this.downloads.Requested).IsEmpty();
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

    // #7, R2: the address answers 404.
    [Test]
    public async Task ABundleTheDownloadHostDoesNotHaveFailsNamingItsAddressAndTheStatus()
    {
        this.downloads.Missing = true;
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains(EchoRelease.Address("1.2.0", Rid));
        await Assert.That(failure.Message).Contains("404");
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R2: a download whose SHA-256 is not the assignment's is never given to Setup.
    [Test]
    public async Task ABundleWhoseSha256DiffersIsRefusedBeforeSetupRuns()
    {
        this.downloads.Replaced = [0x1f, 0x8b, 6, 6, 6];
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains(EchoRelease.Sha256(EchoRelease.Address("1.2.0", Rid)));
        await Assert.That(failure.Message).Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([0x1f, 0x8b, 6, 6, 6])));
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R2: the assignment has no bundle for this machine.
    [Test]
    public async Task AReleaseWithNoBundleForThisMachineFailsNamingItAndDownloadsNothing()
    {
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0") with { Bundles = EchoRelease.Bundles("1.2.0", "linux-arm64", "win-x64") });

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo($"echo 1.2.0 has no bundle for {Rid}.");
        await Assert.That(this.downloads.Requested).IsEmpty();
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status"]);
    }

    [Test]
    public async Task SetupRefusingTheBundleFailsWithItsLastLine()
    {
        this.launcher.Failing["install"] = new LauncherResult(2, "ok: Linux\nerror: The bundle's signature is not one of the keys this Setup holds.");
        var work = new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(failure!.Message).Contains("exited with code 2: error: The bundle's signature is not one of the keys this Setup holds.");

        // #7, R3: the refused download is not kept, so that the next attempt fetches it afresh
        await Assert.That(this.launcher.Runs.Single(run => run.Arguments[0] == "install").Arguments[2]).IsEqualTo(this.Downloaded("1.2.0"));
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R3: once Setup has installed from it, the bundle is deleted, and so is what an earlier version left.
    [Test]
    public async Task OnceInstalledTheBundlesFolderIsEmpty()
    {
        Directory.CreateDirectory(Path.Combine(this.data, "bundles"));
        await File.WriteAllBytesAsync(Path.Combine(this.data, "bundles", $"gateway-1.1.0-{Rid}.tar.gz"), [9, 9, 9]);
        this.launcher.ConnectsAs = Harness;

        await this.Provider().DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.launcher.Machine.Installed).IsEqualTo("1.2.0");
        await Assert.That(this.BundlesLeft).IsEmpty();
    }

    // #7, R3: version 1.2.0 deployed, then a restart that reinstalls it downloads it again.
    [Test]
    public async Task ARedeployDownloadsTheBundleAgain()
    {
        this.launcher.ConnectsAs = Harness;
        var provider = this.Provider();
        await provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);
        this.launcher.Machine = this.launcher.Machine with { Installed = null, Active = false };

        await provider.DeployAsync(new FakeReporter(Assignment(WorkAssignment.Deploy, version: "1.2.0")), CancellationToken.None);

        await Assert.That(this.downloads.Requested).IsEquivalentTo([EchoRelease.Address("1.2.0", Rid), EchoRelease.Address("1.2.0", Rid)]);
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["status", "install", "status", "install"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.BundlesLeft).IsEmpty();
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
    public async Task ThePreflightPassesWhenSudoRunsTheCheck()
    {
        var checks = await this.Provider().PreflightAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo([LocalProvider.SetupCheck]);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(this.launcher.Targets).IsEquivalentTo(["check"]);
        await Assert.That(this.downloads.Requested).IsEmpty();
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
        var setup = (await this.Provider(rid: null).PreflightAsync(CancellationToken.None)).Single(check => check.Name == LocalProvider.SetupCheck);

        await Assert.That(setup.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(setup.Message).Contains("Linux, x64 or arm64");
    }

    [Test]
    public async Task StatusIsReadSnakeCaseAndAFieldItDoesNotKnowIsIgnored()
    {
        var status = MachineStatus.Parse(["ok: something", """{"installed":"1.2.0","key_source":"cogito2","connected":true,"harness":"abc","active":false,"later":1}"""]);

        await Assert.That(status).IsEqualTo(new MachineStatus("1.2.0", "cogito2", true, "abc", false));
        await Assert.That(MachineStatus.Parse(["nothing to read"])).IsNull();
    }

    private static WorkAssignment Assignment(string action, string? version = "1.2.0", string run = "running", bool keepData = true) =>
        new(
            Harness,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            keepData,
            version,
            new WorkTarget(1, run),
            EchoRelease.Runtime,
            version is null ? null : EchoRelease.Bundles(version, "linux-x64", "linux-arm64"));

    /// <summary>Where the assignment's bundle of <paramref name="version"/> for this machine is downloaded to.</summary>
    private string Downloaded(string version) =>
        Path.Combine(this.data, "bundles", $"{EchoRelease.Sha256(EchoRelease.Address(version, Rid))}.tar.gz");

    /// <summary>What is in <c>&lt;data&gt;/bundles/</c>.</summary>
    private IEnumerable<string> BundlesLeft =>
        Directory.Exists(Path.Combine(this.data, "bundles")) ? Directory.EnumerateFileSystemEntries(Path.Combine(this.data, "bundles")) : [];

    private LocalProvider Provider(string? rid = Rid) =>
        new(this.launcher, new AssignmentBundles(this.data, new HttpClient(this.downloads), NullLogger<AssignmentBundles>.Instance, rid), this.logger);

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

        public List<string> Given { get; } = [];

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

        /// <summary>What Setup was given: the content of each bundle installed or upgraded from, read as it ran.</summary>
        private string VersionOf(string bundle)
        {
            var given = File.ReadAllText(bundle);
            lock (this.Given)
            {
                this.Given.Add(given);
            }

            return BundleName().Match(given).Groups[1].Value;
        }

        [GeneratedRegex(@"^echo-(.+)-linux-(x64|arm64)\.tar\.gz$")]
        private static partial Regex BundleName();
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
