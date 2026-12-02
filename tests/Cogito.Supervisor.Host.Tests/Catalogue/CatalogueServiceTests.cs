using System.Net;
using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Host.Tests.Preflight;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Catalogue;

// When the supervisor reports its catalogue (feature 0244, R4; ADR-0462), against a fake platform: once it is enrolled,
// at start, and again only when what it composes changes; and a misconfigured catalogue stops it with 2 (R1).
public sealed class CatalogueServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly CatalogueSignal signal = new();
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
    public async Task ItReportsItsMachineAsDefaultOnceEnrolled()
    {
        var refusals = 2;
        this.platform.CatalogueRefusal = () => refusals-- > 0 ? new HttpResponseMessage(HttpStatusCode.Conflict) : null;

        await this.StartAsync(new CatalogueOptions([new ConfiguredEnvironment("default", null, null, [])]));

        await Waits.UntilAsync(() => this.platform.Catalogues.Count == 1, "the catalogue taken");
        var environment = this.platform.Catalogues.Single().GetProperty("environments").EnumerateArray().Single();
        var size = environment.GetProperty("sizes").EnumerateArray().Single();
        await Assert.That(environment.GetProperty("key").GetString()).IsEqualTo("default");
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
        await Assert.That(this.platform.Catalogues.Single().GetProperty("environments")[0].GetProperty("key").GetString()).IsEqualTo("pi-2");
    }

    // Scenario: A misconfigured catalogue stops the supervisor.
    [Test]
    public async Task AMachineBoundSupervisorConfiguredWithAListOfEnvironmentsExitsWithTwo()
    {
        var output = new StringWriter();

        var exitCode = FakeRegistration.Run(
            ["--environment", "Production", "--data", this.folder, "--Catalogue:Environments:0:Key", "fsn1"],
            output);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output.ToString()).Contains("A machine-bound provider declares one environment, its machine");
    }

    private async Task StartAsync(CatalogueOptions configured, TimeProvider? time = null)
    {
        this.service = new CatalogueService(
            new CatalogueSource(new PreflightTests.FakeProvider(), configured),
            this.client,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            this.signal,
            new PreflightTimings(PreflightTimings.DefaultEvery),
            time ?? TimeProvider.System,
            NullLogger<CatalogueService>.Instance);

        await this.service.StartAsync(CancellationToken.None);
    }
}
