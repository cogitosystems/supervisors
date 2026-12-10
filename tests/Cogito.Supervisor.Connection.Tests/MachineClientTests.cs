using System.Net;
using System.Text.Json;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// A supervisor's report of one of its machines through <see cref="ConnectionClient"/> (feature 0029, R1), its machine work
/// read with its assignments and reported on (R7, ADR-0044), against <see cref="FakePlatform"/>.
/// </summary>
public sealed class MachineClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private static readonly string Machine = Guid.NewGuid().ToString("N");

    private static readonly MachineReport Report = new(
        Machine,
        "ubuntu 24.04",
        12,
        3,
        false,
        DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        "security");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public MachineClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task AMachineIsReportedSignedAtItsRoute()
    {
        var outcome = await this.client.ReportMachineAsync(NodeId, Report, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(MachineReportOutcome.Taken);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/machines/report");
        var sent = this.platform.MachineReports.Single();
        await Assert.That(sent.GetProperty("machine").GetString()).IsEqualTo(Machine);
        await Assert.That(sent.GetProperty("updates_pending").GetInt32()).IsEqualTo(12);
    }

    [Test]
    [Arguments(HttpStatusCode.NotFound, MachineReportOutcome.NotFound)]
    [Arguments(HttpStatusCode.Conflict, MachineReportOutcome.NotEnrolled)]
    [Arguments(HttpStatusCode.Forbidden, MachineReportOutcome.Disabled)]
    [Arguments(HttpStatusCode.BadRequest, MachineReportOutcome.Rejected)]
    [Arguments(HttpStatusCode.Unauthorized, MachineReportOutcome.Rejected)]
    [Arguments(HttpStatusCode.ServiceUnavailable, MachineReportOutcome.Unreachable)]
    public async Task ARefusalIsToldApart(HttpStatusCode status, MachineReportOutcome expected)
    {
        this.platform.MachineReportRefusal = () => new HttpResponseMessage(status);

        var outcome = await this.client.ReportMachineAsync(NodeId, Report, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(expected);
    }

    [Test]
    public async Task APlatformNotThereIsUnreachable()
    {
        this.platform.Unreachable = 1;

        var outcome = await this.client.ReportMachineAsync(NodeId, Report, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(MachineReportOutcome.Unreachable);
    }

    // the machine by its id (protocol 1.12); every one of the machine's facts is written, nulls too
    [Test]
    public async Task TheReportIsSnakeCaseNamingOneMachine()
    {
        var json = JsonSerializer.Serialize(Report with { SecurityUpdatesPending = null }, ConnectionJsonContext.Default.MachineReport);

        using var document = JsonDocument.Parse(json);
        await Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(
            ["machine", "os", "updates_pending", "security_updates_pending", "reboot_required", "last_updated_at", "booted_at", "maintenance"]);
        await Assert.That(document.RootElement.GetProperty("security_updates_pending").ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    // R1, ADR-0075, ADR-0076: GET work answers the machines the node holds, and machine work beside assignments, each
    // naming its machine by id; a provision carries its size and version
    [Test]
    public async Task MachineWorkAndHeldMachinesAreReadWithTheAssignments()
    {
        var other = Guid.NewGuid().ToString("N");
        this.platform.Hold(Machine, FakePlatform.DefaultLocation);
        this.platform.AssignMachine(new FakeMachineAssignment(Machine, 2, MachineAssignment.Maintain, "security"));
        this.platform.AssignMachine(new FakeMachineAssignment(other, 1, MachineAssignment.Provision, Maintenance: null, Size: "b2s", Version: "1.4.0"));

        var work = await this.client.GetWorkAsync(NodeId, CancellationToken.None);

        await Assert.That(work!.Assignments).IsEmpty();
        await Assert.That(work.Held!.Select(held => (held.Machine, held.Location))).IsEquivalentTo(
            [(Machine, FakePlatform.DefaultLocation), (other, FakePlatform.DefaultLocation)]);
        var maintain = work.Machines!.Single(machine => machine.Machine == Machine);
        await Assert.That(maintain.Epoch).IsEqualTo(2);
        await Assert.That(maintain.Action).IsEqualTo(MachineAssignment.Maintain);
        await Assert.That(maintain.Maintenance).IsEqualTo("security");
        await Assert.That(maintain.Named).IsEqualTo($"machine {Machine}");
        var provision = work.Machines!.Single(machine => machine.Machine == other);
        await Assert.That(provision.Action).IsEqualTo(MachineAssignment.Provision);
        await Assert.That(provision.Size).IsEqualTo("b2s");
        await Assert.That(provision.Version).IsEqualTo("1.4.0");
    }

    // a platform before protocol 1.12 sends no held: the node holds no machine
    [Test]
    public async Task AnAnswerWithoutHeldHoldsNone()
    {
        this.platform.SendsHeld = false;

        var work = await this.client.GetWorkAsync(NodeId, CancellationToken.None);

        await Assert.That(work!.Held).IsNull();
    }

    [Test]
    public async Task MachineWorkIsReportedSignedAtItsRoute()
    {
        this.platform.AssignMachine(new FakeMachineAssignment(Machine, 2, MachineAssignment.Update));

        var outcome = await this.client.ReportMachineWorkAsync(NodeId, new MachineWorkReport(Machine, 2, "done", Outcome: "done"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ReportOutcome.Taken);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/machines/work/report");
        var sent = this.platform.MachineWorkReports.Single();
        await Assert.That(sent.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(["machine", "epoch", "phase", "outcome"]);
        await Assert.That(this.platform.MachineAssignments).IsEmpty();
    }

    // answered as a harness's report is
    [Test]
    [Arguments(2, null, ReportOutcome.Taken)]
    [Arguments(1, null, ReportOutcome.Lost)]
    [Arguments(2, HttpStatusCode.NotFound, ReportOutcome.NotFound)]
    [Arguments(2, HttpStatusCode.Forbidden, ReportOutcome.Disabled)]
    [Arguments(2, HttpStatusCode.BadRequest, ReportOutcome.Rejected)]
    [Arguments(2, HttpStatusCode.ServiceUnavailable, ReportOutcome.Unreachable)]
    public async Task AMachineWorkReportIsAnsweredAsAHarnesssIs(int epoch, HttpStatusCode? refused, ReportOutcome expected)
    {
        this.platform.AssignMachine(new FakeMachineAssignment(Machine, 2, MachineAssignment.Reboot));
        this.platform.MachineWorkRefusal = _ => refused is { } status ? new HttpResponseMessage(status) : null;

        var outcome = await this.client.ReportMachineWorkAsync(NodeId, new MachineWorkReport(Machine, epoch, "rebooting"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(expected);
    }

    [Test]
    public async Task AMachineWorkReportToAPlatformNotThereIsUnreachable()
    {
        this.platform.Unreachable = 1;

        var outcome = await this.client.ReportMachineWorkAsync(NodeId, new MachineWorkReport(Machine, 1, "running"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ReportOutcome.Unreachable);
    }
}
