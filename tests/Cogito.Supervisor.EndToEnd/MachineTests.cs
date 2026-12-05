using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>A supervisor's machines (machines.md, feature 0029): reported at its start, signed and valid against the schema.</summary>
[RunOn(OS.Linux)]
public sealed class MachineTests : EndToEndTest
{
    // Scenario: A local supervisor reports its machine at start (its environment's machine, the variant's)
    [Test]
    public async Task ItReportsItsMachineAtStart()
    {
        this.Start(more: ["--Echo:Machine", "true"]);

        await this.EventuallyAsync(() => this.SupervisorSent("machines/report").Any(report => report.Taken), "the supervisor's machine report");

        var report = this.SupervisorSent("machines/report").First(report => report.Taken).Body!.Value;
        await Assert.That(report.GetProperty("environment").GetString()).IsEqualTo("echo");
        await Assert.That(report.TryGetProperty("harness", out _)).IsFalse();
        await Assert.That(report.GetProperty("os").GetString()).IsEqualTo("ubuntu 24.04");
        await Assert.That(report.GetProperty("updates_pending").GetInt32()).IsEqualTo(12);
        await Assert.That(report.GetProperty("security_updates_pending").GetInt32()).IsEqualTo(3);
        await Assert.That(report.GetProperty("reboot_required").GetBoolean()).IsFalse();
        await Assert.That(report.GetProperty("maintenance").GetString()).IsEqualTo("security");
    }

    // The variant without a machine, as process: nothing is reported
    [Test]
    public async Task AProviderWithoutMachinesReportsNone()
    {
        this.Start();

        await this.EventuallyAsync(() => this.SupervisorSent("preflight").Any(preflight => preflight.Taken), "the supervisor's preflight");

        await Assert.That(this.SupervisorSent("machines/report")).IsEmpty();
    }
}
