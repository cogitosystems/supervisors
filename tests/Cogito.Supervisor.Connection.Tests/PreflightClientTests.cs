using System.Net;
using System.Text.Json;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>A supervisor's preflight report through <see cref="ConnectionClient"/> (ADR-0329), against <see cref="FakePlatform"/>.</summary>
public sealed class PreflightClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public PreflightClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task APreflightIsReportedSignedWithEveryCheck()
    {
        var outcome = await this.client.ReportPreflightAsync(
            NodeId,
            [new PreflightCheckBody("disk", "warning", "3.0 GiB free."), new PreflightCheckBody("platform", "passed", "It answers.")],
            CancellationToken.None);

        var report = this.platform.Preflights.Single();
        var checks = report.GetProperty("checks").EnumerateArray().ToList();
        await Assert.That(outcome).IsEqualTo(PreflightReportOutcome.Taken);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/preflight");
        await Assert.That(checks.Select(check => check.GetProperty("name").GetString()!)).IsEquivalentTo(["disk", "platform"]);
        await Assert.That(checks[0].GetProperty("status").GetString()).IsEqualTo("warning");
        await Assert.That(checks[0].GetProperty("message").GetString()).IsEqualTo("3.0 GiB free.");
    }

    [Test]
    public async Task AMessageTooLongForThePlatformIsShortenedAndTheReportStillSent()
    {
        var message = new string('x', 754);

        var outcome = await this.client.ReportPreflightAsync(
            NodeId,
            [new PreflightCheckBody("aws-permissions", "failed", message), new PreflightCheckBody("disk", "passed", "Room.")],
            CancellationToken.None);

        var checks = this.platform.Preflights.Single().GetProperty("checks").EnumerateArray().ToList();
        var sent = checks[0].GetProperty("message").GetString()!;
        await Assert.That(outcome).IsEqualTo(PreflightReportOutcome.Taken);
        await Assert.That(sent.Length).IsEqualTo(ConnectionClient.MaxPreflightMessageLength);
        await Assert.That(sent).IsEqualTo(new string('x', ConnectionClient.MaxPreflightMessageLength - 1) + "…");
        await Assert.That(checks[1].GetProperty("message").GetString()).IsEqualTo("Room.");
    }

    [Test]
    public async Task AMessageIsNotCutInsideACharacter()
    {
        var message = new string('x', ConnectionClient.MaxPreflightMessageLength - 2) + "😀" + "tail";

        await this.client.ReportPreflightAsync(NodeId, [new PreflightCheckBody("disk", "passed", message)], CancellationToken.None);

        var sent = this.platform.Preflights.Single().GetProperty("checks")[0].GetProperty("message").GetString()!;
        await Assert.That(sent).IsEqualTo(new string('x', ConnectionClient.MaxPreflightMessageLength - 2) + "…");
    }

    [Test]
    [Arguments(HttpStatusCode.Conflict, PreflightReportOutcome.NotEnrolled)]
    [Arguments(HttpStatusCode.Forbidden, PreflightReportOutcome.Disabled)]
    [Arguments(HttpStatusCode.NotFound, PreflightReportOutcome.NotFound)]
    [Arguments(HttpStatusCode.BadRequest, PreflightReportOutcome.Rejected)]
    [Arguments(HttpStatusCode.ServiceUnavailable, PreflightReportOutcome.Unreachable)]
    public async Task ARefusalIsToldApart(HttpStatusCode status, PreflightReportOutcome expected)
    {
        this.platform.PreflightRefusal = () => new HttpResponseMessage(status);

        var outcome = await this.client.ReportPreflightAsync(NodeId, [], CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(expected);
    }

    [Test]
    public async Task APlatformNotThereIsUnreachable()
    {
        this.platform.Unreachable = 1;

        var outcome = await this.client.ReportPreflightAsync(NodeId, [], CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(PreflightReportOutcome.Unreachable);
    }

    [Test]
    public async Task TheReportIsSnakeCase()
    {
        var json = JsonSerializer.Serialize(new PreflightReport([new PreflightCheckBody("disk", "passed", "Fine.")]), ConnectionJsonContext.Default.PreflightReport);

        using var document = JsonDocument.Parse(json);
        var check = document.RootElement.GetProperty("checks")[0];
        await Assert.That(check.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(["name", "status", "message"]);
    }
}
