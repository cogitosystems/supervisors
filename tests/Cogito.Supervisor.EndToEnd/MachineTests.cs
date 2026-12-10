using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>
/// A supervisor's machines (machines.md, feature 0029; feature 0061, protocol 1.12): the machine its work holds, reported
/// by id at its start, signed and valid against the schema; and its machine work, lifecycle and upkeep, carried out and
/// reported by machine, or failed by a provider without machines.
/// </summary>
[RunOn(OS.Linux)]
public sealed class MachineTests : EndToEndTest
{
    // Scenario: A local supervisor whose held lists machine L at its location reports machine L by id before any harness
    [Test]
    public async Task ItReportsTheMachineItHoldsByIdAtStart()
    {
        this.Start(more: ["--Echo:Machine", "true"]);

        await this.EventuallyAsync(() => this.SupervisorSent("machines/report").Any(report => report.Taken), "the supervisor's machine report");

        var report = this.SupervisorSent("machines/report").First(report => report.Taken).Body!.Value;
        await Assert.That(report.GetProperty("machine").GetString()).IsEqualTo(StandIn.StandInPlatform.Machine);
        await Assert.That(report.TryGetProperty("location", out _)).IsFalse();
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

    // Scenario: A provider without machines
    [Test]
    public async Task AProviderWithoutMachinesFailsMachineWork()
    {
        this.Start();

        var maintain = this.Platform.AssignMachine("maintain", "security");
        var maintained = await this.MachineWorkEndedAsync(maintain);
        var update = this.Platform.AssignMachine("update");
        var updated = await this.MachineWorkEndedAsync(update);

        foreach (var (ended, action) in new[] { (maintained, "maintain"), (updated, "update") })
        {
            await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed").Because(ended.GetRawText());
            await Assert.That(ended.GetProperty("phase").GetString()).IsEqualTo("failed");
            await Assert.That(ended.GetProperty("message").GetString()).IsEqualTo(
                $"This supervisor's provider, echo-test, has no machines: it can't {action} machine {StandIn.StandInPlatform.Machine}.");
        }
    }

    // Scenario: Maintain (end to end, the variant's machine)
    [Test]
    public async Task MaintainIsCarriedOutAndItsMachineReported()
    {
        this.Start(more: ["--Echo:Machine", "true"]);
        await this.EventuallyAsync(() => this.SupervisorSent("machines/report").Any(report => report.Taken), "the supervisor's machine report at start");

        var maintain = this.Platform.AssignMachine("maintain", "security");
        var ended = await this.MachineWorkEndedAsync(maintain);

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("done").Because(ended.GetRawText());
        await Assert.That(ended.GetProperty("machine").GetString()).IsEqualTo(StandIn.StandInPlatform.Machine);
        await Assert.That(this.Platform.MachineWorkReports().Select(report => report.GetProperty("phase").GetString()!)).IsEquivalentTo(["running", "done"]);

        // read and reported before it ended
        var done = this.SupervisorSent("machines/work/report").Last();
        await Assert.That(this.SupervisorSent("machines/report").Count(report => report.Taken && report.At < done.At)).IsGreaterThanOrEqualTo(2);
    }

    // Feature 0061, R10: the machine's lifecycle, as the platform drives it, each piece reported by machine with its phase
    [Test]
    [Arguments("provision", "provisioning")]
    [Arguments("start", "starting")]
    [Arguments("stop", "stopping")]
    [Arguments("deprovision", "removing")]
    public async Task ALifecycleActionIsCarriedOutAndReportedByMachine(string action, string phase)
    {
        this.Start(more: ["--Echo:Machine", "true"]);

        var work = this.Platform.AssignMachine(action, version: action == "provision" ? EchoBundle.Version : null);
        var ended = await this.MachineWorkEndedAsync(work);

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("done").Because(ended.GetRawText());
        await Assert.That(ended.GetProperty("machine").GetString()).IsEqualTo(StandIn.StandInPlatform.Machine);
        await Assert.That(this.Platform.MachineWorkReports().Select(report => report.GetProperty("phase").GetString()!)).IsEquivalentTo([phase, "done"]);
    }

    /// <summary>Waits for the report that ends <paramref name="work"/>, and answers it.</summary>
    private async Task<System.Text.Json.JsonElement> MachineWorkEndedAsync(StandIn.StandInMachineWork work)
    {
        System.Text.Json.JsonElement? ended = null;
        await this.EventuallyAsync(
            () => (ended = this.Platform.MachineWorkReports()
                .Cast<System.Text.Json.JsonElement?>()
                .FirstOrDefault(report => report!.Value.GetProperty("epoch").GetInt32() == work.Epoch && report.Value.TryGetProperty("outcome", out _))) is not null,
            $"the report that ends {work.Action} of machine {work.Machine} at epoch {work.Epoch}");
        return ended!.Value;
    }
}
