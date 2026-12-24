using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Cogito.Supervisor.Connection.Tests;

// A step of an attempt sent through ConnectionClient (feature 0087 R1, protocol 1.14), against FakePlatform: signed for
// cogito2-steps at its route, snake_case with the nulls left out, and each answer told apart.
public sealed class StepClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private static readonly Step Sent = new(
        "harness",
        Guid.NewGuid().ToString("N"),
        3,
        1,
        "program",
        "cogito-launcher status",
        "--harness 0f8e7d6c5b4a49388271605f4e3d2c1b",
        DateTimeOffset.Parse("2026-12-23T14:02:11Z", CultureInfo.InvariantCulture),
        DateTimeOffset.Parse("2026-12-23T14:02:12Z", CultureInfo.InvariantCulture),
        "done",
        0,
        "{\"exists\":false}\n",
        false);

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public StepClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task AStepIsSentSignedAtItsRoute()
    {
        var outcome = await this.client.SendStepAsync(NodeId, Sent, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(StepOutcome.Recorded);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/steps");
        var step = this.platform.Steps.Single();
        await Assert.That(step.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(
            ["work", "subject", "epoch", "number", "kind", "name", "arguments", "started_at", "ended_at", "outcome", "exit_code", "output", "cut"]);
        await Assert.That(step.GetProperty("output").GetString()).IsEqualTo("{\"exists\":false}\n");
    }

    [Test]
    public async Task ACloudStepLeavesOutWhatItHasNot()
    {
        await this.client.SendStepAsync(NodeId, Sent with { Kind = "cloud", Name = "azure delete", Arguments = null, ExitCode = null, Output = null }, CancellationToken.None);

        var step = this.platform.Steps.Single();
        await Assert.That(step.TryGetProperty("exit_code", out _)).IsFalse();
        await Assert.That(step.TryGetProperty("arguments", out _)).IsFalse();
        await Assert.That(step.TryGetProperty("output", out _)).IsFalse();
    }

    // output is not inflated by escapes JSON doesn't need: a quote, a sign and an accent are written as they are
    [Test]
    public async Task OutputIsNotEscapedBeyondWhatJsonNeeds()
    {
        var body = string.Empty;
        var capture = new CapturingHandler(request => body = request);
        var plain = new ConnectionClient(new HttpClient(capture) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);

        await plain.SendStepAsync(NodeId, Sent with { Output = "it's <ok> & café\n" }, CancellationToken.None);

        await Assert.That(body).Contains("it's <ok> & café\\n");
    }

    [Test]
    [Arguments(HttpStatusCode.NotFound, StepOutcome.NoAttempt)]
    [Arguments(HttpStatusCode.RequestEntityTooLarge, StepOutcome.TooLarge)]
    [Arguments(HttpStatusCode.BadRequest, StepOutcome.Refused)]
    [Arguments(HttpStatusCode.Unauthorized, StepOutcome.Refused)]
    [Arguments(HttpStatusCode.Forbidden, StepOutcome.Refused)]
    [Arguments(HttpStatusCode.Conflict, StepOutcome.Refused)]
    [Arguments(HttpStatusCode.InternalServerError, StepOutcome.Unreachable)]
    [Arguments(HttpStatusCode.ServiceUnavailable, StepOutcome.Unreachable)]
    public async Task EachAnswerIsToldApart(HttpStatusCode status, StepOutcome expected)
    {
        this.platform.StepRefusal = () => new HttpResponseMessage(status);

        var outcome = await this.client.SendStepAsync(NodeId, Sent, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(expected);
    }

    [Test]
    public async Task APlatformNotThereIsUnreachable()
    {
        this.platform.Unreachable = 1;

        var outcome = await this.client.SendStepAsync(NodeId, Sent, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(StepOutcome.Unreachable);
    }

    private sealed class CapturingHandler(Action<string> capture) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture(Encoding.UTF8.GetString(await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
