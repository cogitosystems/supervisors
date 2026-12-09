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

    // On a machine where it cannot run: here, with no launcher (feature 0171, R7). A --releases left in a unit installed
    // before #7 is a key nothing reads (R4): it neither fails the start nor adds a check.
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
                "--releases", "https://example.com",
            ],
            LocalRegistration.Instance,
            output);

        await Assert.That(exitCode).IsEqualTo(CheckCommand.Failed);
        await Assert.That(output.ToString()).Contains("with the local provider");
        await Assert.That(output.ToString()).Contains("  failed  setup: ");
        await Assert.That(output.ToString()).DoesNotContain("releases");
        // its environment is this machine, known by its machine id: where there is none (not Linux), the check says so (ADR-0065)
        await Assert.That(output.ToString()).Contains(
            HasMachineId() ? "  passed  catalogue: " : "  failed  catalogue: /etc/machine-id ");
    }

    private static bool HasMachineId()
    {
        try
        {
            return LocalMachineId.Location() is not null;
        }
        catch (CatalogueException)
        {
            return false;
        }
    }

    [Test]
    public async Task ItsRegistrationIsMachineBoundAndTakesNoSwitches()
    {
        await Assert.That(LocalRegistration.Instance.Kind).IsEqualTo("local");
        await Assert.That(LocalRegistration.Instance.MachineBound).IsTrue();
        await Assert.That(LocalRegistration.Instance.Switches).IsEmpty();
    }
}
