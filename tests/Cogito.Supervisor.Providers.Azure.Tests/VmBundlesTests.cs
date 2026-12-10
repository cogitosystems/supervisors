namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>The bundle fetched by the VM through a fixed run command, its SHA-256 passed, and deleted once installed (R9).</summary>
public sealed class VmBundlesTests
{
    private readonly FakeAzureCloud cloud = new();
    private readonly ListLogger logger = new();

    [Test]
    [Arguments("linux-x64")]
    [Arguments("linux-arm64")]
    public async Task TheVmFetchesTheBundleForItsRuntimeWithItsSha256(string rid)
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.2.0"));

        var bundle = await this.Bundles(rid).GetAsync(work, "1.2.0", CancellationToken.None);

        var sha256 = Assignments.Sha256("1.2.0", rid);
        var run = this.cloud.Runs.Single();
        await Assert.That(run.Script).IsEqualTo(VmBundles.Script);
        await Assert.That(run.Parameters).IsEquivalentTo(new Dictionary<string, string>
        {
            ["BUNDLE_ACTION"] = "fetch",
            ["BUNDLE_SHA256"] = sha256,
            ["BUNDLE_URL"] = Assignments.Address("1.2.0", rid),
        });
        await Assert.That(run.ProtectedParameters).IsEmpty();
        await Assert.That(bundle.Path).IsEqualTo($"/var/lib/cogito/bundles/{sha256}.tar.gz");
    }

    [Test]
    public async Task TheBundleIsDeletedOnceInstalled()
    {
        var sha256 = Assignments.Sha256("1.2.0", "linux-x64");

        await this.Bundles("linux-x64").InstalledAsync(new Bundle($"/var/lib/cogito/bundles/{sha256}.tar.gz"), CancellationToken.None);

        await Assert.That(this.cloud.Runs.Single().Parameters).IsEquivalentTo(new Dictionary<string, string> { ["BUNDLE_ACTION"] = "delete", ["BUNDLE_SHA256"] = sha256 });
    }

    [Test]
    public async Task AReleaseWithNoBundleForTheVmFailsAndRunsNothing()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy) with { Bundles = [new WorkBundle("linux-x64", Assignments.Address("1.2.0", "linux-x64"), Assignments.Sha256("1.2.0", "linux-x64"))] });

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-arm64").GetAsync(work, "1.2.0", CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("echo 1.2.0 has no bundle for linux-arm64.");
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    [Test]
    public async Task ABundleWithNoSha256FailsAndRunsNothing()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy) with { Bundles = [new WorkBundle("linux-x64", Assignments.Address("1.2.0", "linux-x64"), "$(reboot)")] });

        await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.2.0", CancellationToken.None));
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // A download cut short, or not the bundle assigned, fails its check on the VM and the action.
    [Test]
    public async Task AFetchTheVmFailsFailsTheActionWithWhatItSaid()
    {
        this.cloud.Runner = _ => new RunResult(1, "The bundle downloaded from https://releases.example is not the one assigned: its SHA-256 is 00, not 11.", false);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), "1.2.0", CancellationToken.None));

        await Assert.That(failed!.Message).Contains("is not the one assigned");
    }

    [Test]
    public async Task ADeleteThatFailsIsLoggedNotThrown()
    {
        this.cloud.Runner = _ => throw new WorkFailedException("Azure refused: Conflict.");

        await this.Bundles("linux-x64").InstalledAsync(new Bundle($"/var/lib/cogito/bundles/{Assignments.Sha256("1.2.0", "linux-x64")}.tar.gz"), CancellationToken.None);

        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal))).IsTrue();
    }

    // ADR-0077: a provision chooses its bundle as a deploy does, with no runtime to name
    [Test]
    public async Task AProvisionsBundleIsChosenByItsVersionAndRid()
    {
        var chosen = VmBundles.Choose("1.2.0", Assignments.Bundles("1.2.0"), "linux-arm64");

        await Assert.That(chosen).IsEqualTo(new WorkBundle("linux-arm64", Assignments.Address("1.2.0", "linux-arm64"), Assignments.Sha256("1.2.0", "linux-arm64")));
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => Task.FromResult(VmBundles.Choose("1.2.0", null, "linux-x64")));
        await Assert.That(failed!.Message).IsEqualTo("The release 1.2.0 has no bundle for linux-x64.");
    }

    [Test]
    public async Task ADeploysBundleWithNoSha256FailsNamingItsRuntime()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            Task.FromResult(VmBundles.Choose("1.2.0", [Assignments.Bundles("1.2.0")[0] with { Sha256 = "nope" }], "linux-x64", "echo")));

        await Assert.That(failed!.Message).IsEqualTo("echo 1.2.0's bundle for linux-x64 has no SHA-256 to check it by: 'nope'.");
    }

    [Test]
    public async Task TheScriptChecksTheSha256AndKeepsOnlyAWholeBundle()
    {
        await Assert.That(VmBundles.Script).Contains("sha256sum");
        await Assert.That(VmBundles.Script).Contains("curl -fsSL --retry 5");
        await Assert.That(VmBundles.Script).Contains("rm -f \"$file\"");
        await Assert.That(VmBundles.Script).DoesNotContain("\r");
    }

    // ADR-0063: a runner that can't write the folder is told so before anything is downloaded
    [Test]
    public async Task TheScriptRefusesAFolderItsRunnerCannotWriteBeforeDownloading()
    {
        var refusal = VmBundles.Script.IndexOf("is not writable by $(id -un)", StringComparison.Ordinal);

        await Assert.That(refusal).IsGreaterThan(VmBundles.Script.IndexOf("sha256sum -c --status", StringComparison.Ordinal));
        await Assert.That(refusal).IsLessThan(VmBundles.Script.IndexOf("chmod 0700", StringComparison.Ordinal));
        await Assert.That(refusal).IsLessThan(VmBundles.Script.IndexOf("curl ", StringComparison.Ordinal));
    }

    [Test]
    public async Task AFolderTheRunnerCannotWriteFailsTheActionNamingIt()
    {
        this.cloud.Runner = _ => new RunResult(2, "/var/lib/cogito/bundles is not writable by deploy: the provider makes it its runner's when it sets the machine up.", false);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), "1.2.0", CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"{Assignments.Vm} could not fetch the bundle for linux-x64 (exit code 2): /var/lib/cogito/bundles is not writable by deploy: the provider makes it its runner's when it sets the machine up.");
    }

    private VmBundles Bundles(string rid) => new(new AzureScripts(this.cloud, Assignments.Vm), rid, this.logger);
}
