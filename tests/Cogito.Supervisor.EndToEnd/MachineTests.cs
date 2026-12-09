using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>
/// A supervisor's machines (machines.md, feature 0029): reported at its start, signed and valid against the schema; and its
/// machine work, carried out and reported, or failed by a provider without machines.
/// </summary>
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
        await Assert.That(report.GetProperty("location").GetString()).IsEqualTo(StandIn.StandInPlatform.Location);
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

        var configure = this.Platform.AssignMachine("configure", "security");
        var configured = await this.MachineWorkEndedAsync(configure);
        var update = this.Platform.AssignMachine("update");
        var updated = await this.MachineWorkEndedAsync(update);

        foreach (var (ended, action) in new[] { (configured, "configure"), (updated, "update") })
        {
            await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed").Because(ended.GetRawText());
            await Assert.That(ended.GetProperty("phase").GetString()).IsEqualTo("failed");
            await Assert.That(ended.GetProperty("message").GetString()).IsEqualTo(
                $"This supervisor's provider, echo-test, has no machines: it can't {action} machine environment {StandIn.StandInPlatform.Location}.");
        }
    }

    // Scenario: Configure (end to end, the variant's machine)
    [Test]
    public async Task ConfigureIsCarriedOutAndItsMachineReported()
    {
        this.Start(more: ["--Echo:Machine", "true"]);
        await this.EventuallyAsync(() => this.SupervisorSent("machines/report").Any(report => report.Taken), "the supervisor's machine report at start");

        var configure = this.Platform.AssignMachine("configure", "security");
        var ended = await this.MachineWorkEndedAsync(configure);

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("done").Because(ended.GetRawText());
        await Assert.That(ended.GetProperty("location").GetString()).IsEqualTo(StandIn.StandInPlatform.Location);
        await Assert.That(this.Platform.MachineWorkReports().Select(report => report.GetProperty("phase").GetString()!)).IsEquivalentTo(["running", "done"]);

        // read and reported before it ended
        var done = this.SupervisorSent("machines/work/report").Last();
        await Assert.That(this.SupervisorSent("machines/report").Count(report => report.Taken && report.At < done.At)).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>Waits for the report that ends <paramref name="work"/>, and answers it.</summary>
    private async Task<System.Text.Json.JsonElement> MachineWorkEndedAsync(StandIn.StandInMachineWork work)
    {
        System.Text.Json.JsonElement? ended = null;
        await this.EventuallyAsync(
            () => (ended = this.Platform.MachineWorkReports()
                .Cast<System.Text.Json.JsonElement?>()
                .FirstOrDefault(report => report!.Value.GetProperty("epoch").GetInt32() == work.Epoch && report.Value.TryGetProperty("outcome", out _))) is not null,
            $"the report that ends {work.Action} of machine {work.Location} at epoch {work.Epoch}");
        return ended!.Value;
    }
}
