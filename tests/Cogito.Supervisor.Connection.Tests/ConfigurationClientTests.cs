using System.Text.Json.Nodes;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>A harness's configuration through <see cref="ConnectionClient"/> (ADR-0309 to ADR-0311), against <see cref="FakePlatform"/>.</summary>
public sealed class ConfigurationClientTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new();
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;

    public ConfigurationClientTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Gateway);
    }

    public void Dispose() => this.identity.Dispose();

    [Test]
    public async Task TheConfigurationIsItsVersionAndDocument()
    {
        this.platform.Configure("v1", new JsonObject { ["version"] = 1, ["users"] = new JsonArray(), ["agents"] = new JsonArray() });

        var configuration = await this.client.GetConfigurationAsync(NodeId, CancellationToken.None);

        await Assert.That(configuration!.Version).IsEqualTo("v1");
        await Assert.That(configuration.Document["version"]!.GetValue<int>()).IsEqualTo(1);
        await Assert.That(configuration.Document["agents"]!.AsArray().Count).IsEqualTo(0);
    }

    [Test]
    public async Task AConfigurationThePlatformWillNotGiveIsNone()
    {
        var configuration = await this.client.GetConfigurationAsync(NodeId, CancellationToken.None);

        await Assert.That(configuration).IsNull();
    }

    [Test]
    public async Task AnUnreachablePlatformGivesNoConfiguration()
    {
        this.platform.Unreachable = 1;

        var configuration = await this.client.GetConfigurationAsync(NodeId, CancellationToken.None);

        await Assert.That(configuration).IsNull();
    }

    [Test]
    public async Task AnAppliedReportCarriesItsWarnings()
    {
        this.platform.Configure("v1", []);

        var outcome = await this.client.ReportConfigurationAsync(NodeId, "v1", ["users[0].agents names an absent agent"], null, CancellationToken.None);

        var report = this.platform.ConfigurationReports.Single();
        await Assert.That(outcome).IsEqualTo(ConfigurationReportOutcome.Recorded);
        await Assert.That(report.GetProperty("version").GetString()).IsEqualTo("v1");
        await Assert.That(report.GetProperty("applied").GetBoolean()).IsTrue();
        await Assert.That(report.GetProperty("warnings").GetArrayLength()).IsEqualTo(1);
        await Assert.That(report.TryGetProperty("errors", out _)).IsFalse();
    }

    [Test]
    public async Task ARejectedReportCarriesItsErrorsAndNoApplied()
    {
        this.platform.Configure("v1", []);

        var outcome = await this.client.ReportConfigurationAsync(NodeId, "v1", null, ["two users claim one Telegram id"], CancellationToken.None);

        var report = this.platform.ConfigurationReports.Single();
        await Assert.That(outcome).IsEqualTo(ConfigurationReportOutcome.Recorded);
        await Assert.That(report.GetProperty("errors").GetArrayLength()).IsEqualTo(1);
        await Assert.That(report.TryGetProperty("applied", out _)).IsFalse();
        await Assert.That(report.TryGetProperty("warnings", out _)).IsFalse();
    }

    [Test]
    public async Task AReportOfAVersionNoLongerCurrentIsStale()
    {
        this.platform.Configure("v2", []);

        var outcome = await this.client.ReportConfigurationAsync(NodeId, "v1", [], null, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ConfigurationReportOutcome.Stale);
    }

    [Test]
    public async Task AReportThatCannotBeMadeIsUnreachable()
    {
        this.platform.Unreachable = 1;

        var outcome = await this.client.ReportConfigurationAsync(NodeId, "v1", [], null, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(ConfigurationReportOutcome.Unreachable);
    }
}
