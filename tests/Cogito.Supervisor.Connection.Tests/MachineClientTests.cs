using System.Net;
using System.Text.Json;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>A supervisor's report of one of its machines through <see cref="ConnectionClient"/> (feature 0029, R1), against <see cref="FakePlatform"/>.</summary>
public sealed class MachineClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private static readonly MachineReport Report = new(
        "default",
        null,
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
        await Assert.That(sent.GetProperty("environment").GetString()).IsEqualTo("default");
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

    // exactly one of environment and harness is written; every one of the machine's facts is, nulls too
    [Test]
    public async Task TheReportIsSnakeCaseNamingOneMachine()
    {
        var json = JsonSerializer.Serialize(Report with { Environment = null, Harness = "0f8e7d6c5b4a49388271605f4e3d2c1b", SecurityUpdatesPending = null }, ConnectionJsonContext.Default.MachineReport);

        using var document = JsonDocument.Parse(json);
        await Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(
            ["harness", "os", "updates_pending", "security_updates_pending", "reboot_required", "last_updated_at", "booted_at", "maintenance"]);
        await Assert.That(document.RootElement.GetProperty("security_updates_pending").ValueKind).IsEqualTo(JsonValueKind.Null);
    }
}
