using Cogito.Supervisor.Providers.Local.Installation;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

// #86, R1 to R3 and R5 (ADR-0101, ADR-0102): the installer's copy of cogito2's rule, and cogito2 feature 0343 R5's words,
// pinned word for word so that a change to either is followed here on purpose
public sealed class SandboxControllersTests
{
    private const string Pi = "Raspberry Pi 5 Model B Rev 1.0";

    [Test]
    [Arguments("cpuset cpu io memory pids", "")]
    [Arguments("cpuset cpu io memory pids\n", "")]
    [Arguments("cpu io memory", "pids")]
    [Arguments("cpuset cpu io pids", "memory")]
    [Arguments("io", "cpu memory pids")]
    [Arguments("", "cpu memory pids")]
    public async Task MissingNamesTheRequiredControllersTheListLacks(string controllers, string missing) =>
        await Assert.That(string.Join(' ', SandboxControllers.Missing(controllers))).IsEqualTo(missing);

    [Test]
    public async Task APiWhoseCommandLineDisablesAControllerIsToldToEnableItInCmdlineTxt() =>
        await Assert.That(SandboxControllers.Diagnose(["memory"], "console=tty1 cgroup_disable=memory rootwait", Pi + "\0")).IsEqualTo(
            "This machine's memory controller is disabled by its kernel command line (cgroup_disable=memory). Add cgroup_enable=memory to the end of the one line in /boot/firmware/cmdline.txt, then reboot.");

    [Test]
    public async Task AnotherMachineWhoseCommandLineDisablesAControllerIsToldOfItsBootLoader() =>
        await Assert.That(SandboxControllers.Diagnose(["memory"], "cgroup_disable=memory", "Some Board")).IsEqualTo(
            "This machine's kernel command line disables the memory controller (cgroup_disable=memory). Remove it, or add cgroup_enable=memory, where this machine's boot loader keeps its command line, then reboot.");

    [Test]
    public async Task AControllerTheKernelDoesNotOfferIsSaidSo() =>
        await Assert.That(SandboxControllers.Diagnose(["pids"], "console=tty1", string.Empty)).IsEqualTo(
            "This machine's kernel does not offer the pids controller, which the sandbox needs to limit each agent.");

    [Test]
    public async Task SeveralMissingControllersAreAllNamed() =>
        await Assert.That(SandboxControllers.Diagnose(["cpu", "memory", "pids"], "cgroup_disable=cpu,memory", Pi)).IsEqualTo(
            "This machine's cpu and memory controllers are disabled by its kernel command line (cgroup_disable=cpu,memory). Add cgroup_enable=cpu cgroup_enable=memory to the end of the one line in /boot/firmware/cmdline.txt, then reboot. This machine's kernel does not offer the pids controller, which the sandbox needs to limit each agent.");

    [Test]
    public async Task ThreeControllersAreListedWithCommasAndAnd() =>
        await Assert.That(SandboxControllers.Diagnose(["cpu", "memory", "pids"], string.Empty, string.Empty)).IsEqualTo(
            "This machine's kernel does not offer the cpu, memory and pids controllers, which the sandbox needs to limit each agent.");

    [Test]
    [Arguments("memory", "cgroup_disable=memory", Pi, true)]
    [Arguments("memory pids", "cgroup_disable=memory cgroup_disable=pids", "Raspberry Pi 4 Model B", true)]
    [Arguments("memory pids", "cgroup_disable=memory", Pi, false)]
    [Arguments("memory", "cgroup_disable=memory", "Some Board", false)]
    [Arguments("memory", "rootwait", Pi, false)]
    [Arguments("", "cgroup_disable=memory", Pi, false)]
    public async Task OnlyAPiWhoseCommandLineDisablesEveryMissingControllerIsFixable(string missing, string cmdline, string model, bool fixable) =>
        await Assert.That(SandboxControllers.IsPiFixable(missing.Split(' ', StringSplitOptions.RemoveEmptyEntries), cmdline, model)).IsEqualTo(fixable);

    [Test]
    [Arguments("console=tty1 rootwait", "console=tty1 rootwait", "")]
    [Arguments("console=tty1 rootwait\n", "console=tty1 rootwait", "\n")]
    [Arguments("console=tty1 rootwait\r\n", "console=tty1 rootwait", "\r\n")]
    public async Task OneLineIsReadWithItsEnding(string contents, string line, string ending) =>
        await Assert.That(SandboxControllers.ReadPiLine(contents)).IsEqualTo(new PiCommandLine(line, ending));

    [Test]
    [Arguments("console=tty1\nrootwait\n")]
    [Arguments("console=tty1\n\n")]
    [Arguments("")]
    [Arguments("  \n")]
    public async Task NoLineOrMoreThanOneIsNotRead(string contents) =>
        await Assert.That(SandboxControllers.ReadPiLine(contents)).IsNull();

    [Test]
    public async Task EnablingAppendsToTheLineAndKeepsItsWordsAndEnding()
    {
        var line = new PiCommandLine("console=serial0,115200 root=PARTUUID=1234-02 rootwait", "\n");

        await Assert.That(line.WithEnabled(["memory"])).IsEqualTo("console=serial0,115200 root=PARTUUID=1234-02 rootwait cgroup_enable=memory\n");
        await Assert.That(line.WithEnabled(["memory", "pids"])).IsEqualTo("console=serial0,115200 root=PARTUUID=1234-02 rootwait cgroup_enable=memory cgroup_enable=pids\n");
    }

    [Test]
    public async Task EnablingAddsOnlyWhatTheLineDoesNotAlreadyEnable()
    {
        var line = new PiCommandLine("rootwait cgroup_enable=memory", string.Empty);

        await Assert.That(line.Enables("memory")).IsTrue();
        await Assert.That(line.Enables("pids")).IsFalse();
        await Assert.That(line.WithEnabled(["memory", "pids"])).IsEqualTo("rootwait cgroup_enable=memory cgroup_enable=pids");
    }
}
