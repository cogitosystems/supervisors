using System.Net;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>A supervisor's work through <see cref="ConnectionClient"/> (ADR-0295, ADR-0298, ADR-0300), against <see cref="FakePlatform"/>.</summary>
public sealed class WorkClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");
    private static readonly string Harness = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public WorkClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task TheWorkIsTheSupervisorsLiveAssignments()
    {
        this.platform.Assign(new FakeAssignment(Harness, 3, WorkAssignment.Remove, KeepData: false, Generation: 2, Run: "absent"));

        var work = await this.client.GetWorkAsync(NodeId, CancellationToken.None);

        var assignment = work!.Assignments!.Single();
        await Assert.That(work.Machines).IsEmpty();
        await Assert.That(assignment.Harness).IsEqualTo(Harness);
        await Assert.That(assignment.Epoch).IsEqualTo(3);
        await Assert.That(assignment.Action).IsEqualTo(WorkAssignment.Remove);
        await Assert.That(assignment.KeepData).IsFalse();
        await Assert.That(assignment.Target!.Generation).IsEqualTo(2);
        await Assert.That(assignment.Target.Run).IsEqualTo("absent");
    }

    // Feature 0036 R1: keep_key and key_of read from the wire (protocol 1.8)
    [Test]
    public async Task AnAssignmentCarriesKeepKeyAndKeyOf()
    {
        var keyOf = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(Harness, 3, WorkAssignment.Remove, Custody: WorkAssignment.SupervisorCustody, KeepKey: true, KeyOf: keyOf));

        var assignment = (await this.client.GetWorkAsync(NodeId, CancellationToken.None))!.Assignments!.Single();

        await Assert.That(assignment.KeepKey).IsTrue();
        await Assert.That(assignment.KeyOf).IsEqualTo(keyOf);
    }

    // Feature 0036: a platform before 1.8 sends neither, read as false and none
    [Test]
    public async Task AnAssignmentWithoutKeepKeyOrKeyOfReadsAsBefore()
    {
        this.platform.Assign(new FakeAssignment(Harness, 3, WorkAssignment.Remove));

        var assignment = (await this.client.GetWorkAsync(NodeId, CancellationToken.None))!.Assignments!.Single();

        await Assert.That(assignment.KeepKey).IsFalse();
        await Assert.That(assignment.KeyOf).IsNull();
    }

    [Test]
    public async Task AReportAtTheEpochIsTaken()
    {
        this.platform.Assign(new FakeAssignment(Harness, 1, WorkAssignment.Deploy));

        var outcome = await this.client.ReportWorkAsync(NodeId, Harness, new WorkReport(1, "started", "Started.", "process:42", "done"), CancellationToken.None);

        var (harness, report) = this.platform.Reports.Single();
        await Assert.That(outcome).IsEqualTo(ReportOutcome.Taken);
        await Assert.That(harness).IsEqualTo(Harness);
        await Assert.That(report.GetProperty("phase").GetString()).IsEqualTo("started");
        await Assert.That(report.GetProperty("reference").GetString()).IsEqualTo("process:42");
        await Assert.That(report.GetProperty("outcome").GetString()).IsEqualTo("done");
    }

    [Test]
    public async Task AReportWithNoOutcomeSendsNone()
    {
        this.platform.Assign(new FakeAssignment(Harness, 1, WorkAssignment.Deploy));

        await this.client.ReportWorkAsync(NodeId, Harness, new WorkReport(1, "provisioning"), CancellationToken.None);

        await Assert.That(this.platform.Reports.Single().Report.TryGetProperty("outcome", out _)).IsFalse();
    }

    [Test]
    public async Task AReportAtAStaleEpochIsLost()
    {
        this.platform.Assign(new FakeAssignment(Harness, 4, WorkAssignment.Deploy));

        var outcome = await this.client.ReportWorkAsync(NodeId, Harness, new WorkReport(3, "started"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ReportOutcome.Lost);
    }

    [Test]
    public async Task AReportOnAHarnessThatIsGoneIsNotFound()
    {
        var outcome = await this.client.ReportWorkAsync(NodeId, Harness, new WorkReport(1, "started"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ReportOutcome.NotFound);
    }

    [Test]
    public async Task AReportFromADisabledSupervisorIsDisabled()
    {
        this.platform.WorkRefusal = _ => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");

        var outcome = await this.client.ReportWorkAsync(NodeId, Harness, new WorkReport(1, "started"), CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ReportOutcome.Disabled);
    }

    [Test]
    public async Task AConnectionKeyIsReleasedSealedAndOpened()
    {
        this.platform.Assign(new FakeAssignment(Harness, 2, WorkAssignment.Deploy));

        var released = await this.client.ReleaseConnectionKeyAsync(NodeId, Harness, 2, CancellationToken.None);

        await Assert.That(released.Outcome).IsEqualTo(ConnectionKeyOutcome.Released);
        await Assert.That(released.Key).IsEqualTo(this.platform.ConnectionKey);
        await Assert.That(released.Tenant).IsEqualTo(FakePlatform.Tenant);
    }

    [Test]
    public async Task AConnectionKeyOutsideTheAssignmentIsLost()
    {
        this.platform.Assign(new FakeAssignment(Harness, 2, WorkAssignment.Deploy));

        var released = await this.client.ReleaseConnectionKeyAsync(NodeId, Harness, 1, CancellationToken.None);

        await Assert.That(released.Outcome).IsEqualTo(ConnectionKeyOutcome.Lost);
        await Assert.That(released.Key).IsNull();
        await Assert.That(this.platform.KeyReleases).IsEqualTo(0);
    }

    [Test]
    public async Task TheSupervisorsStreamSaysReadyThenWork()
    {
        using var response = await this.client.OpenEventsAsync(NodeId, CancellationToken.None);
        await using var stream = await response.Content.ReadAsStreamAsync();
        await using var events = EventStream.ReadAsync(stream).GetAsyncEnumerator();

        await Assert.That(await events.MoveNextAsync()).IsTrue();
        await Assert.That(events.Current).IsEqualTo(EventStream.Ready);

        this.platform.Assign(new FakeAssignment(Harness, 1, WorkAssignment.Deploy));

        await Assert.That(await events.MoveNextAsync()).IsTrue();
        await Assert.That(events.Current).IsEqualTo(EventStream.Work);
    }
}
