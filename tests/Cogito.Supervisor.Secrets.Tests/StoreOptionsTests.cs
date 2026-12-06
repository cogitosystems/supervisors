using Microsoft.Extensions.Configuration;
using Cogito.Supervisor.Secrets.Azure;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// <c>Store</c>, <c>StoreUri</c> and <c>StoreName</c> (feature 0009 R14, ADR-0035, feature 0031 R3, ADR-0046, feature
/// 0010 R18): the file store unless a store the variant has names a vault and the name the supervisor's entries are kept
/// under.
/// </summary>
public sealed class StoreOptionsTests : DataFolderTest
{
    private static readonly SecretsStoreKind[] Kinds = [KeyVaultStoreKind.Instance];

    private static StoreChoice? Resolve(IConfiguration configuration) => StoreOptions.Resolve(configuration, Kinds);

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("file")]
    [Arguments(" File ")]
    public async Task UnsetOrFileIsTheFileStore(string? store)
    {
        var vault = Resolve(Configuration(("Store", store), ("StoreUri", "not read")));

        await Assert.That(vault).IsNull();
    }

    [Test]
    public async Task KeyVaultIsTheVaultStoreUriNames()
    {
        var vault = Resolve(Configuration(("Store", "keyvault"), ("StoreUri", "https://cogito-test.vault.azure.net/"), ("StoreName", " eu-1 ")));

        await Assert.That(vault!.Kind).IsEqualTo(KeyVaultStoreKind.Instance);
        await Assert.That(vault.Uri).IsEqualTo(new Uri("https://cogito-test.vault.azure.net/"));
        await Assert.That(vault.StoreName).IsEqualTo("eu-1");
        await Assert.That(vault.Prefix).IsEqualTo("eu-1-");
    }

    // Scenario: A vault store needs a StoreName
    [Test]
    [Arguments(null)]
    [Arguments(" ")]
    public async Task KeyVaultWithoutStoreNameAsksForIt(string? name)
    {
        var refusal = Refusal(() => Resolve(Configuration(("Store", "keyvault"), ("StoreUri", "https://cogito-test.vault.azure.net/"), ("StoreName", name))));

        await Assert.That(refusal.Message).Contains("needs --store-name");
    }

    // Scenario: harness is not a StoreName
    [Test]
    [Arguments("harness")]
    [Arguments("EU-1")]
    [Arguments("eu--1")]
    [Arguments("-eu")]
    [Arguments("eu-")]
    [Arguments("eu_1")]
    [Arguments("a-name-of-twenty-five-chr")]
    public async Task AStoreNameThatIsNotANameIsRefused(string name)
    {
        var refusal = Refusal(() => Resolve(Configuration(("Store", "keyvault"), ("StoreUri", "https://cogito-test.vault.azure.net/"), ("StoreName", name))));

        await Assert.That(refusal.Message).Contains($"--store-name is '{name}'");
    }

    // Scenario: A store the variant doesn't have is refused (feature 0010 R18)
    [Test]
    public async Task AnUnknownStoreIsRefusedNamingTheStoresItHas()
    {
        var refusal = Refusal(() => Resolve(Configuration(("Store", "s3"))));

        await Assert.That(refusal.Message).IsEqualTo("'s3' is not a store this supervisor has: --store takes file or keyvault.");
    }

    [Test]
    public async Task AVariantWithNoStoresHasTheFileAlone()
    {
        var refusal = Refusal(() => StoreOptions.Resolve(Configuration(("Store", "secretsmanager")), []));

        await Assert.That(refusal.Message).IsEqualTo("'secretsmanager' is not a store this supervisor has: --store takes file.");
    }

    [Test]
    [Arguments(null)]
    [Arguments(" ")]
    public async Task KeyVaultWithoutStoreUriAsksForIt(string? uri)
    {
        var refusal = Refusal(() => Resolve(Configuration(("Store", "keyvault"), ("StoreUri", uri))));

        await Assert.That(refusal.Message).Contains("needs --store-uri");
    }

    [Test]
    [Arguments("cogito-test")]
    [Arguments("http://cogito-test.vault.azure.net/")]
    [Arguments("https://cogito-test.vault.azure.net/secrets/supervisor-node-id")]
    [Arguments("https://cogito-test.vault.azure.net/?x=1")]
    public async Task AStoreUriThatIsNotAVaultsAddressIsRefused(string uri)
    {
        var refusal = Refusal(() => Resolve(Configuration(("Store", "keyvault"), ("StoreUri", uri))));

        await Assert.That(refusal.Message).Contains("it must look like https://<vault>.vault.azure.net/");
    }
}
