using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>The azure provider's preflight (R13): the identity, the group, the regions and the sizes, each changing nothing.</summary>
public sealed class AzurePreflightTests
{
    private static readonly AzureOptions Options = new(Guid.Parse("00000000-0000-0000-0000-000000000001"), "harnesses");

    private static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment("westeurope", null, null, [new ConfiguredSize("small", null, null, "Standard_B2s", false), new ConfiguredSize("large", null, null, "Standard_D4s_v5", true)]),
    ]);

    private readonly FakeAzureCloud cloud = new();
    private readonly FakeTimeProvider time = new();

    public AzurePreflightTests()
    {
        this.cloud.Sizes["westeurope"] =
        [
            new ProviderType("Standard_B2s", new SizeSpecification(2, 4096, 64, null, "x64", "linux")),
            new ProviderType("Standard_D4s_v5", new SizeSpecification(4, 16384, 64, null, "x64", "linux")),
        ];
    }

    [Test]
    public async Task EveryCheckPassesForAnIdentityThatMayDoEverything()
    {
        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo(
            [AzurePreflight.Identity, AzurePreflight.Providers, AzurePreflight.Group, AzurePreflight.Regions, AzurePreflight.Sizes, AzurePreflight.Quota, AzurePreflight.Vault], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(this.cloud.Calls.Any(call => call is nameof(IAzureCloud.CreateAsync) or nameof(IAzureCloud.EnsureNetworkAsync) or nameof(IAzureCloud.RunAsync)
            or nameof(IAzureCloud.RevokeSecretAsync) || call.StartsWith("Keys.", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.cloud.VaultsFound).IsEquivalentTo([FakeHarnessKeys.VaultName]);
    }

    // Scenario: Preflight finds the vault the supervisor can't keep keys in (feature 0031 R11)
    [Test]
    public async Task AnIdentityThatCannotKeepKeysInTheVaultFailsTheVaultCheckNamingWhatIsMissing()
    {
        this.cloud.VaultMissing.AddRange(["Microsoft.KeyVault/vaults/secrets/getSecret/action", "Microsoft.KeyVault/vaults/secrets/setSecret/action"]);

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var vault = checks.Single(check => check.Name == AzurePreflight.Vault);
        await Assert.That(vault.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(vault.Message).Contains("Microsoft.KeyVault/vaults/secrets/getSecret/action, Microsoft.KeyVault/vaults/secrets/setSecret/action");
        await Assert.That(vault.Message).Contains("vault.bicep");
        await Assert.That(checks.Where(check => check.Name != AzurePreflight.Vault).All(check => check.Status == PreflightStatus.Passed)).IsTrue();
    }

    // Scenario: azure-vault no longer needs a role-assignment right (feature 0010 R23)
    [Test]
    public async Task AnIdentityWithoutARoleAssignmentRightPassesTheVaultCheck()
    {
        this.cloud.VaultMissing.AddRange(["Microsoft.Authorization/roleAssignments/read", "Microsoft.Authorization/roleAssignments/write", "Microsoft.Authorization/roleAssignments/delete"]);

        var vault = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Vault);

        await Assert.That(vault.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(AzurePreflight.VaultActions.Concat(AzurePreflight.VaultDataActions).Any(action => action.StartsWith("Microsoft.Authorization/", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AVaultTheIdentityCannotFindFailsTheVaultCheckAndAsksNoMore()
    {
        this.cloud.VaultId = null;

        var vault = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Vault);

        await Assert.That(vault.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(vault.Message).Contains($"The vault {FakeHarnessKeys.VaultName} (StoreUri) is not one of subscription");
        await Assert.That(vault.Message).Contains("Reader");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.MissingVaultPermissionsAsync));
    }

    // Scenario: Preflight reports what the identity can't do
    [Test]
    public async Task AnIdentityThatCannotWriteVmsFailsTheGroupCheckNamingWhatIsMissing()
    {
        this.cloud.Missing.AddRange(["Microsoft.Compute/virtualMachines/write", "Microsoft.Compute/virtualMachines/runCommands/write"]);

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var group = checks.Single(check => check.Name == AzurePreflight.Group);
        await Assert.That(group.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(group.Message).Contains("Microsoft.Compute/virtualMachines/write, Microsoft.Compute/virtualMachines/runCommands/write");
        await Assert.That(checks.Where(check => check.Name != AzurePreflight.Group).All(check => check.Status == PreflightStatus.Passed)).IsTrue();
    }

    [Test]
    public async Task ASubscriptionNotRegisteredForComputeAndNetworkFailsTheProvidersCheckNamingThem()
    {
        this.cloud.Unregistered.AddRange(["Microsoft.Compute", "Microsoft.Network"]);

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var providers = checks.Single(check => check.Name == AzurePreflight.Providers);
        await Assert.That(providers.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(providers.Message).Contains("isn't registered for Microsoft.Compute, Microsoft.Network");
        await Assert.That(providers.Message).Contains("az provider register");
        await Assert.That(checks.Where(check => check.Name != AzurePreflight.Providers).All(check => check.Status == PreflightStatus.Passed)).IsTrue();
    }

    [Test]
    public async Task AProviderAzureRefusesToReadFailsTheProvidersCheckWithAzuresMessage()
    {
        this.cloud.ProvidersFailure = new WorkFailedException("Azure refused to read the subscription's resource providers: AuthorizationFailed: The client does not have authorization.");

        var providers = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Providers);

        await Assert.That(providers.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(providers.Message).Contains("AuthorizationFailed");
    }

    [Test]
    public async Task AFamilyWithNoRoomForASizeFailsTheQuotaCheckNamingTheSizeAndTheQuota()
    {
        this.cloud.Families["Standard_B2s"] = "standardBSFamily";
        this.cloud.Families["Standard_D4s_v5"] = "standardDSv5Family";
        this.cloud.Quotas["westeurope"] = [new("cores", 0, 10), new("standardBSFamily", 0, 0), new("standardDSv5Family", 0, 4)];

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var quota = checks.Single(check => check.Name == AzurePreflight.Quota);
        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("Standard_B2s in westeurope (2 vCPUs; standardBSFamily: 0 of 0 used)");
        await Assert.That(quota.Message).DoesNotContain("Standard_D4s_v5");
        await Assert.That(checks.Where(check => check.Name != AzurePreflight.Quota).All(check => check.Status == PreflightStatus.Passed)).IsTrue();
    }

    [Test]
    public async Task ARegionWhoseTotalIsUsedUpFailsTheQuotaCheckEvenWhereTheFamilyHasRoom()
    {
        this.cloud.Families["Standard_B2s"] = "standardBSFamily";
        this.cloud.Quotas["westeurope"] = [new("cores", 9, 10), new("standardBSFamily", 0, 10)];

        var quota = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Quota);

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(quota.Message).Contains("Standard_B2s in westeurope (2 vCPUs; cores: 9 of 10 used)");
        await Assert.That(quota.Message).Contains("Standard_D4s_v5 in westeurope (4 vCPUs; cores: 9 of 10 used)");
    }

    [Test]
    public async Task QuotasWithRoomForEverySizePassTheQuotaCheck()
    {
        this.cloud.Families["Standard_B2s"] = "standardBSFamily";
        this.cloud.Families["Standard_D4s_v5"] = "standardDSv5Family";
        this.cloud.Quotas["westeurope"] = [new("cores", 4, 10), new("standardBSFamily", 2, 4), new("standardDSv5Family", 0, 4)];

        var quota = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Quota);

        await Assert.That(quota.Status).IsEqualTo(PreflightStatus.Passed);
    }

    [Test]
    public async Task AGroupAzureRefusesToReadFailsTheGroupCheckWithAzuresMessage()
    {
        this.cloud.GroupFailure = new WorkFailedException("Azure refused: ResourceGroupNotFound: Resource group 'harnesses' could not be found.");

        var group = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Group);

        await Assert.That(group.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(group.Message).Contains("ResourceGroupNotFound");
    }

    // Scenario: Preflight finds a listed size Azure doesn't offer
    [Test]
    public async Task AListedSizeAzureDoesNotOfferFailsTheSizesCheckNamingItAndItsRegion()
    {
        this.cloud.Sizes["westeurope"] = [new ProviderType("Standard_B2s", new SizeSpecification(2, 4096, 64, null, "x64", "linux"))];

        var sizes = (await this.Preflight(Catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Sizes);

        await Assert.That(sizes.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(sizes.Message).Contains("Standard_D4s_v5 in westeurope");
    }

    [Test]
    public async Task AnEnvironmentThatIsNotARegionFailsTheRegionsCheck()
    {
        var catalogue = new CatalogueOptions([.. Catalogue.Environments, new ConfiguredEnvironment("atlantis", null, null, [new ConfiguredSize("small", null, null, "Standard_B2s", false)])]);

        var regions = (await this.Preflight(catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AzurePreflight.Regions);

        await Assert.That(regions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(regions.Message).Contains("atlantis is not a region");
    }

    [Test]
    public async Task AnIdentityWithNoTokenFailsEveryCheckAndAsksNothingElse()
    {
        this.cloud.AuthenticationFailure = new WorkFailedException("DefaultAzureCredential failed to retrieve a token.");

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        await Assert.That(checks.All(check => check.Status == PreflightStatus.Failed)).IsTrue();
        await Assert.That(checks[0].Message).Contains("failed to retrieve a token");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.AuthenticateAsync)]);
    }

    [Test]
    public async Task ACheckAzureDoesNotAnswerFailsAfterTenSeconds()
    {
        this.cloud.Hang = nameof(IAzureCloud.IsRegionAsync);

        var running = this.Preflight(Catalogue).RunAsync(CancellationToken.None);
        while (!this.cloud.Calls.Contains(nameof(IAzureCloud.IsRegionAsync)))
        {
            await Task.Delay(10);
        }

        this.time.Advance(AzurePreflight.Limit);
        var regions = (await running).Single(check => check.Name == AzurePreflight.Regions);

        await Assert.That(regions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(regions.Message).Contains("within 10 seconds");
    }

    private AzurePreflight Preflight(CatalogueOptions catalogue) =>
        new(this.cloud, Options, catalogue, new AzureSizes(this.cloud, this.time), new FakeHarnessKeys(this.cloud), this.time);
}
