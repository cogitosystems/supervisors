using System.Globalization;
using System.Net;
using System.Text;

namespace Cogito.Supervisor.Connection.Tests;

// Asks for logs taken and answered through ConnectionClient (feature 0088 R2, R3, R8, protocol 1.15), against
// FakePlatform: each signed for its own purpose at its route, an ask given once, and each answer told apart.
public sealed class LogsClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private const string Ask = "5d4c3b2a19084f7e8d6c5b4a39281706";

    private const string Harness = "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d";

    private static readonly LogsAnswer Answered = new(
        Ask,
        "done",
        null,
        [new LogEntry(DateTimeOffset.Parse("2026-12-23T14:02:11.204Z", CultureInfo.InvariantCulture), "error", "Cogito2.Gateway.Host", "gateway", "it's <not> & café", false)],
        ["sandbox"]);

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public LogsClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task AsksAreTakenOnce()
    {
        this.platform.AskForLogs(new { id = Ask, scope = "harness", harness = Harness, machine = FakePlatform.DefaultMachine });

        var asks = await this.client.TakeLogsAsync(NodeId, CancellationToken.None);
        var again = await this.client.TakeLogsAsync(NodeId, CancellationToken.None);

        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/logs/take");
        await Assert.That(asks).IsEquivalentTo([new LogsAsk(Ask, "harness", Harness, FakePlatform.DefaultMachine)]);
        await Assert.That(again).IsEmpty();
    }

    [Test]
    public async Task AScopeNotYetKnownStillParses()
    {
        this.platform.AskForLogs(new { id = Ask, scope = "cluster" });

        var asks = await this.client.TakeLogsAsync(NodeId, CancellationToken.None);

        await Assert.That(asks).IsEquivalentTo([new LogsAsk(Ask, "cluster", null, null)]);
    }

    [Test]
    [Arguments(HttpStatusCode.NotFound)]
    [Arguments(HttpStatusCode.Forbidden)]
    [Arguments(HttpStatusCode.ServiceUnavailable)]
    public async Task ATakeAnsweredOtherwiseIsNone(HttpStatusCode status)
    {
        this.platform.TakeRefusal = () => new HttpResponseMessage(status);

        await Assert.That(await this.client.TakeLogsAsync(NodeId, CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task ATakeOfAPlatformNotThereIsNone()
    {
        this.platform.Unreachable = 1;

        await Assert.That(await this.client.TakeLogsAsync(NodeId, CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task AnAnswerIsSentSignedAtItsRoute()
    {
        var outcome = await this.client.SendLogsAsync(NodeId, Answered, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(LogsOutcome.Held);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{NodeId}/logs");
        var answer = this.platform.LogsAnswers.Single();
        await Assert.That(answer.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(["id", "outcome", "entries", "missing"]);
        await Assert.That(answer.GetProperty("entries")[0].EnumerateObject().Select(property => property.Name)).IsEquivalentTo(
            ["time", "level", "source", "log", "text", "cut"]);
    }

    [Test]
    public async Task AnAnswerOfNoEntriesLeavesOutWhatItHasNot()
    {
        await this.client.SendLogsAsync(NodeId, new LogsAnswer(Ask, "too_old", "Setup refused logs.", null, null), CancellationToken.None);

        var answer = this.platform.LogsAnswers.Single();
        await Assert.That(answer.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(["id", "outcome", "message"]);
    }

    // text is not inflated by escapes JSON doesn't need, so that what is measured against 256 KiB is what is sent
    [Test]
    public async Task TheBodyIsWhatIsMeasured()
    {
        var body = ConnectionClient.LogsBody(Answered);

        await Assert.That(Encoding.UTF8.GetString(body)).Contains("it's <not> & café");
        await Assert.That(body.Length).IsGreaterThan(ConnectionClient.LogEntrySize(Answered.Entries![0]));
    }

    [Test]
    [Arguments(HttpStatusCode.NotFound, LogsOutcome.Gone)]
    [Arguments(HttpStatusCode.RequestEntityTooLarge, LogsOutcome.TooLarge)]
    [Arguments(HttpStatusCode.BadRequest, LogsOutcome.Refused)]
    [Arguments(HttpStatusCode.Unauthorized, LogsOutcome.Refused)]
    [Arguments(HttpStatusCode.Forbidden, LogsOutcome.Refused)]
    [Arguments(HttpStatusCode.Conflict, LogsOutcome.Refused)]
    [Arguments(HttpStatusCode.InternalServerError, LogsOutcome.Unreachable)]
    [Arguments(HttpStatusCode.ServiceUnavailable, LogsOutcome.Unreachable)]
    public async Task EachAnswerIsToldApart(HttpStatusCode status, LogsOutcome expected)
    {
        this.platform.LogsRefusal = () => new HttpResponseMessage(status);

        await Assert.That(await this.client.SendLogsAsync(NodeId, Answered, CancellationToken.None)).IsEqualTo(expected);
    }

    [Test]
    public async Task AnAnswerToAPlatformNotThereIsUnreachable()
    {
        this.platform.Unreachable = 1;

        await Assert.That(await this.client.SendLogsAsync(NodeId, Answered, CancellationToken.None)).IsEqualTo(LogsOutcome.Unreachable);
    }
}
