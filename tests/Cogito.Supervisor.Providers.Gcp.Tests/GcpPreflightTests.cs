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
            [GcpPreflight.Identity, GcpPreflight.Permissions, GcpPreflight.Regions, GcpPreflight.Sizes, GcpPreflight.OsLogin], CollectionOrdering.Matching);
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

    private GcpPreflight Preflight(CatalogueOptions catalogue) =>
        new(this.cloud, Options, catalogue, new GcpSizes(this.cloud, this.time), this.time);
}
