using System.Security.Cryptography;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host;
using Cogito.Supervisor.Host.Preflight;

namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary><c>cogito-supervisor check</c> with the provider <c>local</c>, given to the host by its registration (#3, R3).</summary>
public sealed class LocalCheckTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-local-check-" + Guid.NewGuid().ToString("N"));
    private readonly string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly FakePlatformServer server = new(new FakePlatform("supervisors"));

    public LocalCheckTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private string Data => Path.Combine(this.folder, "data");

    public void Dispose()
    {
        this.server.Dispose();
        try
        {
            Directory.Delete(this.folder, recursive: true);
        }
        catch (IOException)
        {
            // a log file still held by the logger is removed with the temporary folder later
        }
    }

    // On a machine where it cannot run: here, with no launcher (feature 0171, R7). Its releases are a folder, given with
    // its own switch, so that nothing is asked of the network.
    [Test]
    public async Task WithoutItsLauncherItExitsSixSayingSo()
    {
        var output = new StringWriter();

        var exitCode = SupervisorProgram.Run(
            [
                "check",
                "--environment", "Production",
                "--data", this.Data,
                "--key-source", "configuration",
                "--StoreKey", this.key,
                "--Connection:PlatformBaseUrl", this.server.Address.AbsoluteUri,
                "--releases", this.folder,
            ],
            LocalRegistration.Instance,
            output);

        await Assert.That(exitCode).IsEqualTo(CheckCommand.Failed);
        await Assert.That(output.ToString()).Contains("with the local provider");
        await Assert.That(output.ToString()).Contains("  failed  setup: ");
        await Assert.That(output.ToString()).Contains("  passed  releases: ");
        await Assert.That(output.ToString()).Contains("  passed  catalogue: ");
    }

    [Test]
    public async Task ItsRegistrationIsMachineBoundHoldsOneHarnessAndTakesReleases()
    {
        await Assert.That(LocalRegistration.Instance.Kind).IsEqualTo("local");
        await Assert.That(LocalRegistration.Instance.MachineBound).IsTrue();
        await Assert.That(LocalRegistration.Instance.HoldsOneHarness).IsTrue();
        await Assert.That(LocalRegistration.Instance.Switches["--releases"]).IsEqualTo(Bundles.ReleasesKey);
    }
}
