namespace Cogito.Supervisor.Secrets.Tests;

/// <summary><c>Store</c> and <c>StoreUri</c> (feature 0009 R14, ADR-0035): the file store unless <c>keyvault</c> names a vault.</summary>
public sealed class StoreOptionsTests : DataFolderTest
{
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("file")]
    [Arguments(" File ")]
    public async Task UnsetOrFileIsTheFileStore(string? store)
    {
        var vault = StoreOptions.Resolve(Configuration(("Store", store), ("StoreUri", "not read")));

        await Assert.That(vault).IsNull();
    }

    [Test]
    public async Task KeyVaultIsTheVaultStoreUriNames()
    {
        var vault = StoreOptions.Resolve(Configuration(("Store", "keyvault"), ("StoreUri", "https://cogito-test.vault.azure.net/")));

        await Assert.That(vault).IsEqualTo(new Uri("https://cogito-test.vault.azure.net/"));
    }

    [Test]
    public async Task AnUnknownStoreIsRefusedNamingBoth()
    {
        var refusal = Refusal(() => StoreOptions.Resolve(Configuration(("Store", "s3"))));

        await Assert.That(refusal.Message).IsEqualTo("'s3' is not a store. --store takes file or keyvault.");
    }

    [Test]
    [Arguments(null)]
    [Arguments(" ")]
    public async Task KeyVaultWithoutStoreUriAsksForIt(string? uri)
    {
        var refusal = Refusal(() => StoreOptions.Resolve(Configuration(("Store", "keyvault"), ("StoreUri", uri))));

        await Assert.That(refusal.Message).Contains("needs --store-uri");
    }

    [Test]
    [Arguments("cogito-test")]
    [Arguments("http://cogito-test.vault.azure.net/")]
    [Arguments("https://cogito-test.vault.azure.net/secrets/supervisor-node-id")]
    [Arguments("https://cogito-test.vault.azure.net/?x=1")]
    public async Task AStoreUriThatIsNotAVaultsAddressIsRefused(string uri)
    {
        var refusal = Refusal(() => StoreOptions.Resolve(Configuration(("Store", "keyvault"), ("StoreUri", uri))));

        await Assert.That(refusal.Message).Contains("--store-uri is not a Key Vault's address");
    }
}
