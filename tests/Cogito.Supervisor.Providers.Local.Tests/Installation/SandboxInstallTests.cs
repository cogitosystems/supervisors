using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Providers.Local.Installation;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

// #86 (ADR-0101, ADR-0102): install refuses a machine without the sandbox's controllers, having made nothing, unless on a
// Raspberry Pi at a terminal the fix is accepted and made; then it installs and offers to reboot
public sealed class SandboxInstallTests : InstallerTestBase
{
    private const string Controllers = SandboxControllers.ControllersPath;

    private const string CommandLine = SandboxControllers.CommandLinePath;

    private const string Model = SandboxControllers.ModelPath;

    private const string CmdlineTxt = SandboxControllers.PiCommandLinePath;

    private const string Copy = CmdlineTxt + ".before-cogito";

    private const string PiLine = "console=serial0,115200 root=PARTUUID=1234-02 rootwait";

    private const string RebootQuestion = "Reboot now, so that a harness can be deployed? [y/N] ";

    private const string RebootLater = "Reboot this machine before a harness is deployed: until then Setup refuses it.";

    private const string PiRecipe =
        "This machine's memory controller is disabled by its kernel command line (cgroup_disable=memory). Add cgroup_enable=memory to the end of the one line in /boot/firmware/cmdline.txt, then reboot.";

    // Scenario: A machine with the controllers installs as before
    [Test]
    public async Task AMachineWithTheControllersInstallsAsBefore()
    {
        this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.TerminalsOpened).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).DoesNotContain("controller");
        await Assert.That(this.Output.ToString()).DoesNotContain("Reboot");
        await Assert.That(this.Host.Lines).DoesNotContain("systemctl reboot");
    }

    // Scenario: A machine without cgroups v2 is refused
    [Test]
    public async Task AMachineWithoutCgroupsV2IsRefused()
    {
        this.Host.Files.Remove(Controllers);

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            "This machine has no cgroups v2 (/sys/fs/cgroup/cgroup.controllers), which the sandbox needs to limit each agent.");
        await this.MadeNothingAsync();
    }

    // Scenario: A kernel without a controller is refused, nothing offered
    [Test]
    public async Task AKernelWithoutAControllerIsRefusedAndNothingIsOffered()
    {
        this.Host.Files[Controllers] = "cpu io memory";
        this.Host.Files[CommandLine] = "console=tty1 root=/dev/sda1";
        var terminal = this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            "This machine's kernel does not offer the pids controller, which the sandbox needs to limit each agent.");
        await Assert.That(terminal.Written).IsEmpty();
        await this.MadeNothingAsync();
    }

    // Scenario: Another machine's command line is named, not guessed at
    [Test]
    public async Task AnotherMachinesCommandLineIsNamedNotGuessedAt()
    {
        this.Host.Files[Controllers] = "cpuset cpu io pids";
        this.Host.Files[CommandLine] = "BOOT_IMAGE=/vmlinuz cgroup_disable=memory quiet";
        this.Host.Files[Model] = "Some Board\0";
        this.Host.Files[CmdlineTxt] = PiLine + "\n";
        var terminal = this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        var said = this.Output.ToString();
        await Assert.That(said).Contains("(cgroup_disable=memory)");
        await Assert.That(said).Contains("where this machine's boot loader keeps its command line");
        await Assert.That(said).DoesNotContain("/boot/firmware/cmdline.txt");
        await Assert.That(terminal.Written).IsEmpty();
        await this.MadeNothingAsync(CmdlineTxt);
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + "\n");
    }

    // Scenario: Several missing controllers are all named
    [Test]
    public async Task SeveralMissingControllersAreAllNamed()
    {
        this.GivenAPi("cpuset cpu io");
        var terminal = this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            PiRecipe + " This machine's kernel does not offer the pids controller, which the sandbox needs to limit each agent.");
        await Assert.That(terminal.Written).IsEmpty();
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: On a Pi at a terminal the edit is made, the install done and a reboot offered
    [Test]
    public async Task OnAPiAtATerminalTheEditIsMadeTheInstallDoneAndARebootOffered()
    {
        this.GivenAPi();
        var terminal = this.Host.Terminal = new FakeTerminal("y", "y");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + " cgroup_enable=memory\n");
        await Assert.That(this.Host.Files[Copy]).IsEqualTo(PiLine + "\n");
        await Assert.That(this.Host.Files.ContainsKey(CmdlineTxt + ".new")).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsTrue();
        await Assert.That(terminal.Written).IsEqualTo(
            $"{PiRecipe}{Environment.NewLine}Add cgroup_enable=memory to /boot/firmware/cmdline.txt now? The machine must reboot before a harness is deployed. [y/N] {RebootQuestion}");
        await Assert.That(terminal.Disposed).IsTrue();
        await Assert.That(this.Host.TerminalsOpened).IsEqualTo(1);

        var said = this.Output.ToString();
        await Assert.That(said).Contains("Added cgroup_enable=memory to /boot/firmware/cmdline.txt (it was copied to cmdline.txt.before-cogito).");
        await Assert.That(said.TrimEnd()).EndsWith("Rebooting.");

        // the edit before the connection key is used, and the reboot after everything else
        var lines = this.Host.Lines.ToList();
        await Assert.That(lines[^1]).IsEqualTo("systemctl reboot");
        await Assert.That(lines.IndexOf("systemctl enable --now cogito-supervisor")).IsLessThan(lines.Count - 1);
        await Assert.That(said.IndexOf("Added cgroup_enable=memory", StringComparison.Ordinal))
            .IsLessThan(said.IndexOf("Connecting supervisor", StringComparison.Ordinal));
        await Assert.That(said.IndexOf("Installed cogito-supervisor.service", StringComparison.Ordinal))
            .IsLessThan(said.IndexOf("Rebooting.", StringComparison.Ordinal));
    }

    // Scenario: The reboot declined
    [Test]
    [Arguments("n")]
    [Arguments("")]
    public async Task TheRebootDeclinedSaysToRebootBeforeAHarnessIsDeployed(string answer)
    {
        this.GivenAPi();
        this.Host.Terminal = new FakeTerminal("yes", answer);

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString().TrimEnd()).EndsWith(RebootLater);
        await Assert.That(this.Host.Lines).DoesNotContain("systemctl reboot");
    }

    // R6, Reliability: a reboot asked for and refused by systemd
    [Test]
    public async Task ARebootSystemdRefusesIsSaidAndTheInstallStillSucceeds()
    {
        this.GivenAPi();
        this.Host.Terminal = new FakeTerminal("Y", "YES");
        this.Host.Failing = "systemctl reboot";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        var said = this.Output.ToString();
        await Assert.That(said).Contains("'systemctl reboot' failed with exit code 1: it did not work");
        await Assert.That(said.TrimEnd()).EndsWith(RebootLater);
    }

    // Scenario: No terminal on a Pi
    [Test]
    public async Task NoTerminalOnAPiIsRefusedWithTheRecipe()
    {
        this.GivenAPi();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            $"{PiRecipe}{Environment.NewLine}Run the install at a terminal to have the installer make this change.");
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + "\n");
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: The edit declined
    [Test]
    [Arguments("")]
    [Arguments("n")]
    [Arguments("sure")]
    public async Task TheEditDeclinedIsRefusedWithTheRecipe(string answer)
    {
        this.GivenAPi();
        this.Host.Terminal = new FakeTerminal(answer);

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(PiRecipe);
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + "\n");
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: Edited and not yet rebooted
    [Test]
    public async Task EditedAndNotYetRebootedIsToldToReboot()
    {
        this.GivenAPi();
        this.Host.Files[CmdlineTxt] = PiLine + " cgroup_enable=memory\n";
        var terminal = this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(
            "/boot/firmware/cmdline.txt already enables the memory controller: reboot, then install again.");
        await Assert.That(terminal.Written).IsEmpty();
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: A cmdline.txt of more than one line is not edited
    [Test]
    public async Task ACmdlineTxtOfMoreThanOneLineIsNotEdited()
    {
        this.GivenAPi();
        this.Host.Files[CmdlineTxt] = PiLine + "\nquiet splash\n";
        var terminal = this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString().TrimEnd()).IsEqualTo(PiRecipe);
        await Assert.That(terminal.Written).IsEmpty();
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: The copy is never overwritten
    [Test]
    public async Task TheCopyIsNeverOverwritten()
    {
        this.GivenAPi();
        this.Host.Files[Copy] = "the line as it first was\n";
        this.Host.Terminal = new FakeTerminal("y", "n");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files[Copy]).IsEqualTo("the line as it first was\n");
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + " cgroup_enable=memory\n");
        await Assert.That(this.Output.ToString()).Contains("(the copy made before, cmdline.txt.before-cogito, is kept)");
    }

    // Scenario: The edit can't be written
    [Test]
    public async Task TheEditThatCannotBeWrittenFailsAndNothingElseIsMade()
    {
        this.GivenAPi();
        this.Host.Unwritable.UnionWith([Copy, CmdlineTxt + ".new"]);
        this.Host.Terminal = new FakeTerminal("y");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(1);
        var said = this.Output.ToString();
        await Assert.That(said).Contains("Couldn't change /boot/firmware/cmdline.txt (Read-only file system");
        await Assert.That(said).Contains("which is as it was. Nothing else was made.");
        await Assert.That(said).DoesNotContain("was changed and is kept");
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + "\n");
        await this.MadeNothingAsync(CmdlineTxt);
    }

    // Scenario: A failure after the edit says the edit stays
    [Test]
    public async Task AFailureAfterTheEditSaysTheEditStays()
    {
        this.GivenAPi();
        var terminal = this.Host.Terminal = new FakeTerminal("y");
        this.Platform.Refusal = () => FakePlatform.Problem(System.Net.HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(3);
        await Assert.That(this.Output.ToString().TrimEnd()).EndsWith(
            "No service was installed." + Environment.NewLine + "/boot/firmware/cmdline.txt was changed and is kept: reboot this machine before a harness is deployed.");
        await Assert.That(this.Host.Files[CmdlineTxt]).IsEqualTo(PiLine + " cgroup_enable=memory\n");
        await Assert.That(this.Host.Lines).DoesNotContain("systemctl reboot");
        await Assert.That(terminal.Disposed).IsTrue();
    }

    // Scenario: Uninstall checks nothing
    [Test]
    public async Task UninstallChecksNothing()
    {
        await this.InstallAsync();
        this.GivenAPi();
        this.Host.Terminal = new FakeTerminal();

        var exitCode = await this.UninstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsFalse();
        await Assert.That(this.Host.TerminalsOpened).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).DoesNotContain("controller");
    }

    // the Pi of the scenarios: the firmware's cgroup_disable=memory, and cmdline.txt one line
    private void GivenAPi(string controllers = "cpuset cpu io pids")
    {
        this.Host.Files[Controllers] = controllers;
        this.Host.Files[CommandLine] = "coherent_pool=1M 8250.nr_uarts=1 cgroup_disable=memory numa_policy=interleave " + PiLine + "\n";
        this.Host.Files[Model] = "Raspberry Pi 5 Model B Rev 1.0\0";
        this.Host.Files[CmdlineTxt] = PiLine + "\n";
    }

    // nothing but what the test put there (given): no unit, credential, rule or launcher, no user, no service, no data
    private async Task MadeNothingAsync(params string[] given)
    {
        await Assert.That(this.Written.Except(given)).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line =>
            line.StartsWith("useradd", StringComparison.Ordinal)
            || line.StartsWith("systemd-creds encrypt", StringComparison.Ordinal)
            || (line.StartsWith("systemctl", StringComparison.Ordinal) && !line.StartsWith("systemctl --version", StringComparison.Ordinal)))).IsFalse();
        await Assert.That(this.Platform.Paths).IsEmpty();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }
}
