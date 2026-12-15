using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>The gcp provider's preflight (R17): its identity, permissions, regions, sizes and OS Login, each changing nothing.</summary>
public sealed class GcpPreflightTests
{
    private static readonly GcpOptions Options = new(FakeGcpCloud.Project);

    private static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment("europe-west6", null, null, [new ConfiguredSize("small", null, null, "e2-standard-2", true)]),
    ]);

    private readonly FakeGcpCloud cloud = new();
    private readonly FakeTimeProvider time = new();

    public GcpPreflightTests()
    {
        this.cloud.Types["europe-west6"] =
        [
            new GcpType(new ProviderType("e2-standard-2", new SizeSpecification(2, 8192, 64, null, "x64", "linux")), ["europe-west6-a"]),
        ];
    }

    [Test]
    public async Task EveryCheckPassesForAServiceAccountThatMayDoEverythingAndChangesNothing()
    {
        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo(
            [GcpPreflight.Identity, GcpPreflight.Permissions, GcpPreflight.Regions, GcpPreflight.Sizes, GcpPreflight.Quota, GcpPreflight.OsLogin],
            CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(checks[0].Message).IsEqualTo($"The supervisor is {FakeGcpCloud.Account}, in the project cogito-test (123456789012).");
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.cloud.LoginKeys).IsEmpty();
    }

    // #67: OS Login makes its POSIX user at the first key it registers, which the supervisor does only once it has work
    [Test]
    public async Task OsLoginPassesForAServiceAccountThatHasNeverLoggedIn()
    {
        this.cloud.LoginUser = null;

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var osLogin = checks.Single(check => check.Name == GcpPreflight.OsLogin);
        await Assert.That(osLogin.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(osLogin.Message).Contains("when the supervisor first registers a login key");
        await Assert.That(this.cloud.LoginKeys).IsEmpty();
    }

    // Scenario: A missing permission fails preflight
    [Test]
    public async Task AMissingPermissionFailsPreflightNamingIt()
    {
        this.cloud.Missing.Add("compute.routers.create");

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var permissions = checks.Single(check => check.Name == GcpPreflight.Permissions);
        await Assert.That(permissions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(permissions.Message).StartsWith("The service account lacks compute.routers.create on cogito-test");
    }

    // Scenario: A size no zone offers fails preflight
    [Test]
    public async Task ASizeNoZoneOffersFailsPreflightNamingTheTypeAndTheRegion()
    {
        var catalogue = new CatalogueOptions(
        [
            new ConfiguredEnvironment("europe-west6", null, null, [new ConfiguredSize("arm", null, null, "c4a-standard-2", true)]),
        ]);

        var checks = await this.Preflight(catalogue).RunAsync(CancellationToken.None);

        var sizes = checks.Single(check => check.Name == GcpPreflight.Sizes);
        await Assert.That(sizes.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(sizes.Message).StartsWith("No zone offers c4a-standard-2 in europe-west6");
    }

    [Test]
    public async Task ARegionComputeEngineDoesntKnowFailsPreflight()
    {
        var catalogue = new CatalogueOptions(
        [
            new ConfiguredEnvironment("europe-north9", null, null, [new ConfiguredSize("small", null, null, "e2-standard-2", true)]),
        ]);

        var checks = await this.Preflight(catalogue).RunAsync(CancellationToken.None);

        var regions = checks.Single(check => check.Name == GcpPreflight.Regions);
        await Assert.That(regions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(regions.Message).StartsWith("europe-north9 is not a region of Compute Engine");
    }

    [Test]
    public async Task EveryPermissionCheckedIsOneTheTemplatesRolesGrant() =>
        await Assert.That(GcpPreflight.Needed.All(permission => permission.Split('.')[0] is "compute" or "secretmanager" or "resourcemanager")).IsTrue();

    // Feature 0075, gcp-quota

    // Scenario: A series' own quota with no room fails
    [Test]
    public async Task ASeriesOwnQuotaWithNoRoomFails()
    {
        this.Offer(("n2-standard-2", 2));
        this.cloud.RegionQuotas["europe-west6"] = [new("CPUS", 0, 24), new("N2_CPUS", 0, 0)];

        var quota = await this.QuotaCheck("n2-standard-2");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("no room for n2-standard-2 in europe-west6 (2 vCPUs; N2_CPUS: 0 of 0 used):");
        await Assert.That(quota.Message).Contains("Quotas & System Limits");
    }

    // Scenario: A series with no quota of its own is held to CPUS
    [Test]
    public async Task ASeriesWithNoQuotaOfItsOwnIsHeldToCpus()
    {
        this.Offer(("n1-standard-4", 4));
        this.cloud.RegionQuotas["europe-west6"] = [new("CPUS", 22, 24), new("N2_CPUS", 0, 24)];

        var quota = await this.QuotaCheck("n1-standard-4");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("(4 vCPUs; CPUS: 22 of 24 used)");
    }

    // Scenario: A series' own quota is checked instead of CPUS
    [Test]
    public async Task ASeriesOwnQuotaIsCheckedInsteadOfCpus()
    {
        this.cloud.RegionQuotas["europe-west6"] = [new("CPUS", 24, 24), new("E2_CPUS", 0, 8)];

        var quota = await this.QuotaCheck("e2-standard-2");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Passed);
    }

    // Scenario: The project's total with no room fails, though the region has room
    [Test]
    public async Task TheProjectsTotalWithNoRoomFails()
    {
        this.cloud.RegionQuotas["europe-west6"] = [new("CPUS", 0, 24)];
        this.cloud.ProjectQuotas.Add(new("CPUS_ALL_REGIONS", 32, 32));

        var quota = await this.QuotaCheck("e2-standard-2");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("CPUS_ALL_REGIONS: 32 of 32 used");
    }

    // Scenario: Room everywhere passes
    [Test]
    public async Task RoomEverywherePasses()
    {
        this.cloud.RegionQuotas["europe-west6"] = [new("CPUS", 22, 24), new("E2_CPUS", 6, 8)];
        this.cloud.ProjectQuotas.Add(new("CPUS_ALL_REGIONS", 30, 32));

        var quota = await this.QuotaCheck("e2-standard-2");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(quota.Message).IsEqualTo("The project's vCPU quotas leave room for one more VM of every type listed.");
    }

    // Each region's quotas are read once, and the project's once, whatever the types listed.
    [Test]
    public async Task EachRegionsQuotasAndTheProjectsAreReadOnce()
    {
        this.Offer(("e2-standard-2", 2), ("n2-standard-2", 2));

        await this.QuotaCheck("e2-standard-2", "n2-standard-2");

        await Assert.That(this.cloud.QuotasRead).IsEquivalentTo(["europe-west6", "project"], CollectionOrdering.Matching);
    }

    // Scenario: Compute Engine refuses
    [Test]
    public async Task ComputeEngineRefusingFailsTheQuotaCheckWithItsMessage()
    {
        this.cloud.QuotaFailure = new WorkFailedException("Google Cloud refused reading europe-west6's quotas: PERMISSION_DENIED");
        this.cloud.Missing.Add("compute.regions.get");

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var quota = checks.Single(check => check.Name == GcpPreflight.Quota);
        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("PERMISSION_DENIED");
        await Assert.That(checks.Single(check => check.Name == GcpPreflight.Permissions).Message).Contains("compute.regions.get");
    }

    // A type no zone offers is gcp-sizes' alone.
    [Test]
    public async Task ATypeNoZoneOffersIsNotTheQuotaChecks()
    {
        var quota = await this.QuotaCheck("z9-huge-1");

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(this.cloud.QuotasRead).IsEmpty();
    }

    // Scenario: No credentials
    [Test]
    public async Task NoCredentialsLeaveTheQuotaNotChecked()
    {
        this.cloud.IdentityFailure = new WorkFailedException("The metadata server names no service account.");

        var quota = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == GcpPreflight.Quota);

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).IsEqualTo("Not checked: the supervisor has no Google Cloud credentials (gcp-identity).");
    }

    [Test]
    [Arguments("n2-standard-2", "N2_CPUS")]
    [Arguments("e2-micro", "E2_CPUS")]
    [Arguments("c4a-highcpu-8", "C4A_CPUS")]
    [Arguments("f1-micro", "F1_CPUS")]
    public async Task ATypesSeriesQuotaIsItsNameUpToItsFirstDash(string type, string metric) =>
        await Assert.That(GcpPreflight.SeriesQuotaOf(type)).IsEqualTo(metric);

    [Test]
    public async Task ReadingTheQuotasIsChecked() =>
        await Assert.That(GcpPreflight.Needed).Contains("compute.regions.get").And.Contains("compute.projects.get");

    private void Offer(params (string Type, int Vcpu)[] types) =>
        this.cloud.Types["europe-west6"] =
        [
            .. types.Select(type => new GcpType(new ProviderType(type.Type, new SizeSpecification(type.Vcpu, 8192, 64, null, "x64", "linux")), ["europe-west6-a"])),
        ];

    private async Task<PreflightCheck> QuotaCheck(params string[] types)
    {
        var catalogue = new CatalogueOptions(
        [
            new ConfiguredEnvironment("europe-west6", null, null, [.. types.Select((type, index) => new ConfiguredSize($"size{index}", null, null, type, index == 0))]),
        ]);
        return (await this.Preflight(catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == GcpPreflight.Quota);
    }

    private GcpPreflight Preflight(CatalogueOptions catalogue) =>
        new(this.cloud, Options, catalogue, new GcpSizes(this.cloud, this.time), this.time);
}
