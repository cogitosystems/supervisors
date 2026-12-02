using System.Net;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Host.Tests.Preflight;

/// <summary>
/// When the supervisor runs and reports its preflight (feature 0169, R4; ADR-0329), against a fake platform: once it
/// starts, retried until it has enrolled; when asked; and on its timer. A report that does not send waits for the next run.
/// </summary>
public sealed class PreflightServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly PreflightSignal signal = new();
    private readonly HttpClient http;
    private readonly ConnectionClient client;
    private PreflightService? service;

    public PreflightServiceTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
        this.http = new HttpClient(this.platform);
    }

    private int Sent => this.platform.Paths.Count(path => path.EndsWith("/preflight", StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.http.Dispose();
        this.identity.Dispose();
    }

    [Test]
    public async Task ItReportsOnceItStartsWithEveryCheck()
    {
        await this.StartAsync(TimeProvider.System);

        await WaitUntilAsync(() => this.platform.Preflights.Count == 1);

        var checks = this.platform.Preflights.Single().GetProperty("checks").EnumerateArray().ToList();
        await Assert.That(checks.Select(check => check.GetProperty("name").GetString()!)).IsEquivalentTo(
            ["platform", "secret-store", "disk", "data-folder", "fake"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.GetProperty("status").GetString() == "passed")).IsTrue();
    }

    [Test]
    public async Task TheReportAtStartIsRunAgainUntilTheSupervisorHasEnrolled()
    {
        var refusals = 2;
        this.platform.PreflightRefusal = () => refusals-- > 0 ? new HttpResponseMessage(HttpStatusCode.Conflict) : null;

        await this.StartAsync(TimeProvider.System);

        await WaitUntilAsync(() => this.platform.Preflights.Count == 1);
        await Assert.That(this.Sent).IsEqualTo(3);
    }

    [Test]
    public async Task ItReportsWhenAskedAndOnItsTimer()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await this.StartAsync(time);
        await WaitUntilAsync(() => this.platform.Preflights.Count == 1);

        // asked, by the stream's preflight or a failed action
        this.signal.Request();
        await WaitUntilAsync(() => this.platform.Preflights.Count == 2);

        // and when Preflight:Every passes
        await WaitUntilAsync(() =>
        {
            time.Advance(TimeSpan.FromMinutes(1));
            return this.platform.Preflights.Count == 3;
        });
    }

    [Test]
    public async Task RunsAskedForTogetherAreOneRun()
    {
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(time, checks: TimeProvider.System);
        await WaitingAsync(time, 1);

        this.signal.Request();
        this.signal.Request();
        this.signal.Request();
        await WaitUntilAsync(() => this.platform.Preflights.Count == 2);

        // once it waits again, every run it was going to make for those requests has been made
        await WaitingAsync(time, 2);
        await Assert.That(this.platform.Preflights.Count).IsEqualTo(2);
    }

    [Test]
    public async Task AReportThatDoesNotSendIsNotSentAgainUntilTheNextRun()
    {
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(time, checks: TimeProvider.System);
        await WaitingAsync(time, 1);

        this.platform.PreflightRefusal = () => new HttpResponseMessage(HttpStatusCode.BadRequest);
        this.signal.Request();
        await WaitUntilAsync(() => this.Sent == 2);

        // once it waits for the next run, it has given up on that report
        await WaitingAsync(time, 2);
        await Assert.That(this.Sent).IsEqualTo(2);
    }

    // The service waits for its next run on a timer of Preflight:Every; the checks, on another clock, make none of that length.
    private static async Task WaitingAsync(WatchedTime time, int times) =>
        await WaitUntilAsync(() => time.Made(PreflightTimings.DefaultEvery) == times, $"the service waiting for its next run ({times})");

    private async Task StartAsync(TimeProvider time, TimeProvider? checks = null)
    {
        var preflight = new SupervisorPreflight(
            new PreflightTests.FakeProvider(),
            "/var/lib/cogito/supervisor",
            () => new Uri("http://platform.test/"),
            () => "the-identity-key",
            new PreflightTests.FakeMachine(),
            this.http,
            checks ?? time,
            NullLogger<SupervisorPreflight>.Instance);

        this.service = new PreflightService(
            preflight,
            this.client,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            this.signal,
            new PreflightTimings(PreflightTimings.DefaultEvery),
            time,
            NullLogger<PreflightService>.Instance);

        await this.service.StartAsync(CancellationToken.None);
    }

    private static Task WaitUntilAsync(Func<bool> condition, string what = "the preflights the test waits for") =>
        Waits.UntilAsync(condition, what);
}
