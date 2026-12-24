namespace Cogito.Supervisor.Providers.Tests;

// VmBundles' fixed scripts as steps (feature 0087 R4): named as VmBundles calls them, their environment as arguments.
public sealed class VmBundlesStepTests
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Test]
    public async Task EachScriptIsAStepWithItsEnvironment()
    {
        var scripts = new FakeScripts { Answer = new ScriptResult(0, $"/var/lib/cogito/bundles/{Sha256}.tar.gz\n", false) };
        var source = new VmBundles(scripts, "linux-x64", new ListLogger());
        var work = new FakeWork(FakeWork.Deploy(Guid.NewGuid().ToString("N")) with { Bundles = [new WorkBundle("linux-x64", "https://releases.example/b.tar.gz", Sha256)] });
        using var steps = new StepScopes();

        var bundle = await source.GetAsync(work, "1.2.0", CancellationToken.None);
        scripts.Answer = new ScriptResult(1, "rm: cannot remove", false, Cut: true);
        await source.InstalledAsync(bundle, CancellationToken.None);

        var recorded = steps.Steps;
        await Assert.That(recorded.Select(step => (step.Kind, step.Name, step.Outcome, step.ExitCode, step.Cut))).IsEquivalentTo(
            [("script", "fetch bundle", "done", (int?)0, false), ("script", "delete bundle", "failed", 1, true)],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(recorded[0].Arguments).IsEqualTo($"BUNDLE_ACTION=fetch BUNDLE_SHA256={Sha256} BUNDLE_URL=https://releases.example/b.tar.gz");
    }

    [Test]
    public async Task AScriptThatRanOutOfTimeIsTimedOut()
    {
        var scripts = new FakeScripts { Answer = new ScriptResult(-1, "  % Total", true) };
        var source = new VmBundles(scripts, "linux-x64", new ListLogger());
        var work = new FakeWork(FakeWork.Deploy(Guid.NewGuid().ToString("N")) with { Bundles = [new WorkBundle("linux-x64", "https://releases.example/b.tar.gz", Sha256)] });
        using var steps = new StepScopes();

        await Assert.ThrowsAsync<WorkFailedException>(() => source.GetAsync(work, "1.2.0", CancellationToken.None));

        var step = steps.Steps.Single();
        await Assert.That(step.Outcome).IsEqualTo("timed_out");
        await Assert.That(step.ExitCode).IsNull();
        await Assert.That(step.Output).IsEqualTo("  % Total");
    }

    private sealed class FakeScripts : IMachineScripts
    {
        public string Machine => "machine-1";

        public ScriptResult Answer { get; set; } = new(0, string.Empty, false);

        public Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(this.Answer);
    }
}
