using System.Security.Cryptography;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// A provider from another assembly plugs in through its registration alone (#3, R1, R2, R6): its switches reach its
/// configuration, its validation stops the supervisor before any store opens, and whether it is machine-bound decides
/// how the catalogue is read.
/// </summary>
public sealed class RegistrationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-registration-" + Guid.NewGuid().ToString("N"));
    private readonly string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly FakePlatformServer server = new(new FakePlatform("supervisors"));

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

    // Scenario: a provider from another assembly.
    [Test]
    public async Task ItsSwitchReachesItsConfigurationAndItsChecksArePrinted()
    {
        var registration = new FakeRegistration();

        var (exitCode, output) = this.Check(registration, "--fake-target", "x", "--Catalogue:Environments:0:Key", "edge");

        await Assert.That(exitCode).IsEqualTo(CheckCommand.Passed);
        await Assert.That(registration.Created.Single().Target).IsEqualTo("x");
        await Assert.That(registration.Created.Single().DataDirectory).IsEqualTo(Path.GetFullPath(this.Data));
        await Assert.That(output).Contains("with the fake provider");
        await Assert.That(output).Contains("fake: It reaches x.");
    }

    // Scenario: invalid provider options.
    [Test]
    public async Task OptionsItRefusesExitOneWithItsMessageAndOpenNoStore()
    {
        var registration = new FakeRegistration();

        var (exitCode, output) = this.Check(registration, "--Catalogue:Environments:0:Key", "edge");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.BadArgument);
        await Assert.That(output).Contains(FakeRegistration.NoTarget);
        await Assert.That(registration.Created).IsEmpty();
        await Assert.That(File.Exists(StoreKeys.StorePath(this.Data))).IsFalse();
    }

    // Scenario: machine-bound or not. Not machine-bound, Catalogue:Environments are the provider's environments.
    [Test]
    public async Task AProviderThatIsNotMachineBoundDeclaresTheEnvironmentsConfigured()
    {
        var (exitCode, output) = this.Check(
            new FakeRegistration(),
            "--fake-target", "x",
            "--Catalogue:Environments:0:Key", "edge",
            "--Catalogue:Environments:1:Key", "core");

        await Assert.That(exitCode).IsEqualTo(CheckCommand.Passed);
        await Assert.That(output).Contains("catalogue: It declares 2 environments");
    }

    // ... and machine-bound, its catalogue is this machine, which a list of environments contradicts.
    [Test]
    public async Task AMachineBoundProviderRefusesAListOfEnvironments()
    {
        var (exitCode, output) = this.Check(
            new FakeRegistration(machineBound: true),
            "--fake-target", "x",
            "--Catalogue:Environments:0:Key", "edge");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("A machine-bound provider declares one environment, its machine");
    }

    private (int ExitCode, string Output) Check(FakeRegistration registration, params string[] args)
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
                .. args,
            ],
            registration,
            output);
        return (exitCode, output.ToString());
    }
}
