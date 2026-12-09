using System.Net;
using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Host.Tests.Preflight;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Tests.Catalogue;

// When the supervisor reports its catalogue (feature 0244, R4; ADR-0462), against a fake platform: once it is enrolled,
// at start, and again only when what it composes changes; and a misconfigured catalogue stops it with 2 (R1).
public sealed class CatalogueServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly CatalogueSignal signal = new();
    private readonly PreflightTests.FakeProvider provider = new();
    private readonly RecordingLogger logger = new();
    private readonly ConnectionClient client;
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-" + Guid.NewGuid().ToString("N"));
    private CatalogueService? service;

    public CatalogueServiceTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
        if (Directory.Exists(this.folder))
        {
            Directory.Delete(this.folder, recursive: true);
        }
    }

    // Scenario: A self-hosted supervisor declares its machine.
    [Test]
    public async Task ItReportsItsMachineAtItsLocationOnceEnrolled()
    {
        var refusals = 2;
        this.platform.CatalogueRefusal = () => refusals-- > 0 ? new HttpResponseMessage(HttpStatusCode.Conflict) : null;

        await this.StartAsync(new CatalogueOptions([new ConfiguredEnvironment(null, null, null, [])]));

        await Waits.UntilAsync(() => this.platform.Catalogues.Count == 1, "the catalogue taken");
        var environment = this.platform.Catalogues.Single().GetProperty("environments").EnumerateArray().Single();
        var size = environment.GetProperty("sizes").EnumerateArray().Single();
        await Assert.That(environment.GetProperty("location").GetString()).IsEqualTo(Locations.OfScope("fake", "machine"));
        await Assert.That(size.GetProperty("key").GetString()).IsEqualTo("default");
        await Assert.That(size.GetProperty("display_name").GetString()).IsEqualTo("Default");
        await Assert.That(size.GetProperty("default").GetBoolean()).IsTrue();
        await Assert.That(size.GetProperty("vcpu").GetInt32()).IsEqualTo(2);
        await Assert.That(size.GetProperty("memory_mib").GetInt32()).IsEqualTo(4096);
        await Assert.That(size.GetProperty("architecture").GetString()).IsEqualTo("x64");
    }

    [Test]
    public async Task AnUnchangedCatalogueIsNotSentAgain()
    {
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(new CatalogueOptions([new ConfiguredEnvironment("pi-2", null, null, [])]), time);
        await Waits.UntilAsync(() => this.platform.Catalogues.Count == 1, "the catalogue taken");
        await Waits.UntilAsync(() => time.Made(PreflightTimings.DefaultEvery) >= 1, "the service waiting");

        // each preflight run asks it to compare; once it waits again, it has compared and sent nothing
        this.signal.Request();
        await Waits.UntilAsync(() => time.Made(PreflightTimings.DefaultEvery) >= 2, "the service waiting again");

        await Assert.That(this.platform.Catalogues.Count).IsEqualTo(1);
        await Assert.That(this.platform.Catalogues.Single().GetProperty("environments")[0].GetProperty("location").GetString()).IsEqualTo(Locations.OfScope("fake", "pi-2"));
    }

    // Feature 0016, R2: a catalogue refused for its kind's behaviour (ADR-0012) is final until what it composes changes.
    [Test]
    public async Task ACatalogueRefusedForItsKindIsLoggedAndNotSentAgain()
    {
        const string detail = "Environment 'pi-2' is machine-bound, and this supervisor reports that it is not.";
        var requests = 0;
        var refusing = true;
        this.platform.CatalogueRefusal = () =>
        {
            Interlocked.Increment(ref requests);
            return Volatile.Read(ref refusing)
                ? FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType, detail)
                : null;
        };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(new CatalogueOptions([new ConfiguredEnvironment("pi-2", null, null, [])]), time);
        await Waits.UntilAsync(() => time.Made(PreflightTimings.DefaultEvery) >= 1, "the service waiting");

        // several preflight runs ask it to compare; an unchanged catalogue is neither sent nor logged again
        for (var run = 2; run <= 4; run++)
        {
            this.signal.Request();
            await Waits.UntilAsync(() => time.Made(PreflightTimings.DefaultEvery) >= run, "the service waiting again");
        }

        await Assert.That(Volatile.Read(ref requests)).IsEqualTo(1);
        await Assert.That(this.logger.Errors).IsEquivalentTo([$"Supervisor {NodeId}'s catalogue was refused for its kind: {detail}"]);

        // what it composes changes: the new catalogue is sent
        Volatile.Write(ref refusing, false);
        this.provider.TypeName = "Renamed";
        this.signal.Request();
        await Waits.UntilAsync(() => this.platform.Catalogues.Count == 1, "the changed catalogue taken");

        await Assert.That(Volatile.Read(ref requests)).IsEqualTo(2);
        await Assert.That(this.logger.Errors.Count).IsEqualTo(1);
    }

    // Scenario: A misconfigured catalogue stops the supervisor.
    [Test]
    public async Task AMachineBoundSupervisorConfiguredWithAListOfEnvironmentsExitsWithTwo()
    {
        var output = new StringWriter();

        var exitCode = FakeRegistration.Run(
            ["--environment", "Production", "--data", this.folder, "--Catalogue:Environments:0:Region", "fsn1"],
            output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("A machine-bound provider declares one environment, its machine");
    }

    private async Task StartAsync(CatalogueOptions configured, TimeProvider? time = null)
    {
        this.service = new CatalogueService(
            new CatalogueSource(this.provider, configured),
            this.client,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            this.signal,
            new PreflightTimings(PreflightTimings.DefaultEvery),
            time ?? TimeProvider.System,
            this.logger);

        await this.service.StartAsync(CancellationToken.None);
    }

    private sealed class RecordingLogger : ILogger<CatalogueService>
    {
        private readonly List<(LogLevel Level, string Message)> entries = [];

        public List<string> Errors
        {
            get
            {
                lock (this.entries)
                {
                    return [.. this.entries.Where(entry => entry.Level == LogLevel.Error).Select(entry => entry.Message)];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (this.entries)
            {
                this.entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
