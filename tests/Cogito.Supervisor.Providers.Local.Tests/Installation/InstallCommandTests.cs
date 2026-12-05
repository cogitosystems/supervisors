using Cogito.Supervisor.Providers.Local.Installation;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>The verbs as <c>supervisor.sh</c> passes them on: read off the command line before any host is built.</summary>
public sealed class InstallCommandTests
{
    [Test]
    [Arguments("install", true)]
    [Arguments("uninstall", true)]
    [Arguments("--data", false)]
    [Arguments("Install", false)]
    public async Task OnlyTheFirstArgumentNamesAVerb(string first, bool handled)
    {
        await Assert.That(InstallCommand.Handles([first, "--data", "install"])).IsEqualTo(handled);
        await Assert.That(InstallCommand.Handles([])).IsFalse();
        await Assert.That(InstallCommand.Handles(["--data", "x", "install"])).IsFalse();
    }

    [Test]
    public async Task InstallReadsItsOptions()
    {
        var options = InstallCommand.ParseInstall(["--data", "/var/lib/cogito/edge-2", "--key", "the-key", "--name", "edge-2", "--store-key", "-"]);

        await Assert.That(options).IsEqualTo(new InstallOptions("/var/lib/cogito/edge-2", "the-key", "edge-2", true));
    }

    [Test]
    public async Task InstallIsNamedSupervisorUnlessToldOtherwise()
    {
        var options = InstallCommand.ParseInstall(["--data", "/var/lib/cogito/supervisor"]);

        await Assert.That(options).IsEqualTo(new InstallOptions("/var/lib/cogito/supervisor", null, "supervisor", false));
    }

    // Feature 0025: the machine decides unless --key-source names one of the two a service is installed with.
    [Test]
    [Arguments("systemd", StoreKeySource.Systemd)]
    [Arguments("cogito2", StoreKeySource.Cogito2)]
    public async Task InstallReadsTheKeySource(string named, StoreKeySource source)
    {
        var options = InstallCommand.ParseInstall(["--data", "/var/lib/cogito/supervisor", "--key-source", named]);

        await Assert.That(options.KeySource).IsEqualTo(source);
        await Assert.That(InstallCommand.ParseInstall(["--data", "/var/lib/cogito/supervisor"]).KeySource).IsNull();
    }

    // Feature 0025, Scenario: A key source the installer doesn't know
    [Test]
    [Arguments("dpapi")]
    [Arguments("keyvault")]
    [Arguments("Cogito2")]
    public async Task AKeySourceTheInstallerDoesNotKnowIsRefusedBeforeAnythingIsMade(string named)
    {
        var host = new FakeHost();
        var output = new StringWriter();

        var exitCode = await InstallCommand.RunAsync(["install", "--data", "/var/lib/cogito/supervisor", "--key-source", named], host, output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("--key-source is systemd or cogito2");
        await Assert.That(output.ToString()).Contains("[--key-source systemd|cogito2]");
        await Assert.That(host.Commands).IsEmpty();
    }

    [Test]
    public async Task UninstallReadsItsOptions()
    {
        await Assert.That(InstallCommand.ParseUninstall([])).IsEqualTo(new UninstallOptions("supervisor", false));
        await Assert.That(InstallCommand.ParseUninstall(["--delete-data", "--name", "edge-2"])).IsEqualTo(new UninstallOptions("edge-2", true));
    }

    [Test]
    public async Task AStoreKeyGivenAsAnArgumentIsRefusedAndNeverRepeated()
    {
        var host = new FakeHost();
        var output = new StringWriter();

        var exitCode = await InstallCommand.RunAsync(["install", "--data", "/var/lib/cogito/supervisor", "--store-key", "c2VjcmV0LWtleS1tYXRlcmlhbA=="], host, output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("--store-key takes only '-'");
        await Assert.That(output.ToString()).DoesNotContain("c2VjcmV0LWtleS1tYXRlcmlhbA==");
        await Assert.That(host.Commands).IsEmpty();
    }

    [Test]
    [Arguments("install", "--verbose")]
    [Arguments("install", "--data")]
    [Arguments("uninstall", "--data")]
    public async Task AnArgumentItDoesNotTakeIsRefusedWithItsUsage(string verb, string argument)
    {
        var host = new FakeHost();
        var output = new StringWriter();

        var exitCode = await InstallCommand.RunAsync([verb, argument], host, output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("Usage:");
        await Assert.That(host.Commands).IsEmpty();
    }

    [Test]
    public async Task TheVerbReachesTheInstaller()
    {
        var host = new FakeHost { IsRoot = false };
        var output = new StringWriter();

        var exitCode = await InstallCommand.RunAsync(["uninstall", "--name", "edge-2"], host, output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("uninstall needs sudo");
    }
}
