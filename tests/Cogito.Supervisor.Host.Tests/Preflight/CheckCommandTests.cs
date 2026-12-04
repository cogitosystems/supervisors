using System.Security.Cryptography;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Preflight;

/// <summary>
/// <c>cogito-supervisor check</c> (feature 0169, R9; ADR-0332): it opens the store, runs the preflight, prints every check
/// and exits 0, or 6 when a check failed, or 2 for a store key that does not open the store; it neither enrols nor reports.
/// </summary>
public sealed class CheckCommandTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-check-" + Guid.NewGuid().ToString("N"));
    private readonly string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly FakePlatform platform = new("supervisors");
    private readonly FakePlatformServer server;

    public CheckCommandTests()
    {
        Directory.CreateDirectory(this.folder);
        this.server = new FakePlatformServer(this.platform);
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

    // With a provider whose own checks pass (local's need a launcher, which no test machine has), so that every check does.
    [Test]
    public async Task WhenEveryCheckPassesEachIsPrintedAndItExitsZero()
    {
        var output = new StringWriter();
        Directory.CreateDirectory(this.Data);

        var exitCode = await CheckCommand.RunAsync(
            () => SecretStoreComposition.Open(this.Data, new ConfiguredStoreKey(this.key, isDevelopment: true, NullLogger.Instance)),
            released: null,
            this.Data,
            new PreflightTests.FakeProvider(),
            this.server.Address.AbsoluteUri,
            NullLoggerFactory.Instance,
            output);

        await Assert.That(exitCode).IsEqualTo(CheckCommand.Passed);
        foreach (var name in new[] { "platform", "secret-store", "disk", "data-folder", "fake" })
        {
            await Assert.That(output.ToString()).Contains($"  {name}: ");
        }

        await Assert.That(output.ToString()).DoesNotContain("failed ");
    }

    [Test]
    public async Task AStoreKeyThatIsNotOneExitsWithTwo()
    {
        var output = new StringWriter();
        var exitCode = FakeRegistration.Run(
            ["check", "--environment", "Production", "--data", this.Data, "--key-source", "configuration", "--StoreKey", "certainly-not-one"],
            output);

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output.ToString()).DoesNotContain("certainly-not-one");
    }
}
