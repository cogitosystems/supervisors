using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>A bundle the supervisor can't have, or mustn't run, fails the assignment and nothing else (ADR-0007).</summary>
[RunOn(OS.Linux)]
public sealed class BundleTests : EndToEndTest
{
    [Test]
    public async Task ABundleThatIsNotThereFailsNamingTheVersion()
    {
        this.Platform.Release("1.0.9", path: null, EchoBundle.Sha256);
        var run = this.Start();

        var harness = this.Platform.NewHarness();
        var ended = await this.EndedAsync(this.Platform.Assign(harness, "deploy", "1.0.9"));

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(ended.GetProperty("message").GetString()).Contains("1.0.9").And.Contains("404");
        await this.BeatsAsync(DateTimeOffset.UtcNow);
        await Assert.That(run.HasExited).IsFalse();
    }

    [Test]
    public async Task ATamperedBundleNeverRuns()
    {
        var tampered = Path.Join(this.Folder, "tampered.tar.gz");
        this.Platform.Release(EchoBundle.Version, tampered, await EchoBundle.TamperAsync(tampered));
        this.Start();

        var harness = this.Platform.NewHarness();
        var ended = await this.EndedAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version));

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(ended.GetProperty("message").GetString()).Contains("signature");
        await Assert.That(this.SupervisorSent("work/key")).IsEmpty();
        await Assert.That(this.GatewaySent(harness, "enroll")).IsEmpty();
        await Assert.That(Directory.Exists(this.Harnesses) ? Directory.GetFiles(this.Harnesses, "*.pid", SearchOption.AllDirectories) : []).IsEmpty();
    }
}
