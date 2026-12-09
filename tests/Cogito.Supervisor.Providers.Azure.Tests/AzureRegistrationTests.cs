using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>The azure provider's options (R2): a subscription and a resource group, and sizes in every environment.</summary>
public sealed class AzureRegistrationTests
{
    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["Azure:Subscription"] = "00000000-0000-0000-0000-000000000001",
        ["Azure:ResourceGroup"] = "harnesses",
        ["Store"] = "keyvault",
        ["StoreUri"] = "https://cogito-vault.vault.azure.net/",
        ["StoreName"] = "eu-1",
        ["Catalogue:Environments:0:Region"] = "westeurope",
        ["Catalogue:Environments:0:Sizes:0:Key"] = "small",
        ["Catalogue:Environments:0:Sizes:0:Type"] = "Standard_B2s",
        ["Catalogue:Environments:0:Sizes:1:Key"] = "large",
        ["Catalogue:Environments:0:Sizes:1:Type"] = "Standard_D4s_v5",
        ["Catalogue:Environments:0:Sizes:1:Default"] = "true",
    };

    [Test]
    public async Task ItIsACloudKindNamedAzure()
    {
        await Assert.That(AzureRegistration.Instance.Kind).IsEqualTo("azure");
        await Assert.That(AzureRegistration.Instance.MachineBound).IsFalse();
        await Assert.That(AzureRegistration.Instance.Connector.Provider).IsEqualTo("azure");
    }

    // Scenario: An azure supervisor reports that it holds keys
    [Test]
    public async Task ItHoldsKeys()
    {
        await Assert.That(AzureRegistration.Instance.HoldsKeys).IsTrue();
        await Assert.That(AzureRegistration.Instance.Connector.HoldsKeys).IsTrue();
    }

    // Scenario: An azure supervisor with a file store doesn't start
    [Test]
    [Arguments(null)]
    [Arguments("file")]
    public async Task AStoreThatIsNotAVaultIsRefused(string? store)
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Store"] = store };

        var refused = Assert.Throws<ProviderOptionsException>(() => AzureRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains("keeps its store and its harnesses' keys in a Key Vault");
        await Assert.That(refused.Message).Contains("Store=keyvault");
    }

    [Test]
    public async Task ValidOptionsAreTaken()
    {
        AzureRegistration.Instance.Validate(Configuration(Valid));

        var options = AzureOptions.Read(Configuration(Valid));
        await Assert.That(options.Subscription).IsEqualTo(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        await Assert.That(options.ResourceGroup).IsEqualTo("harnesses");
    }

    // Scenario: An environment with no sizes is refused at start
    [Test]
    public async Task AnEnvironmentWithNoSizesIsRefused()
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Catalogue:Environments:1:Region"] = "northeurope" };

        var refused = Assert.Throws<ProviderOptionsException>(() => AzureRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains("northeurope lists no sizes");
        await Assert.That(refused.Message).Contains("each with its Type");
    }

    // Scenario: A missing resource group is refused at start
    [Test]
    [Arguments("Azure:ResourceGroup", null, "Azure:ResourceGroup is not set")]
    [Arguments("Azure:ResourceGroup", "bad/name", "Azure:ResourceGroup is 'bad/name'")]
    [Arguments("Azure:ResourceGroup", "ends.", "Azure:ResourceGroup is 'ends.'")]
    [Arguments("Azure:Subscription", null, "Azure:Subscription is not set")]
    [Arguments("Azure:Subscription", "my-subscription", "Azure:Subscription is 'my-subscription': it is the subscription's id, a GUID.")]
    public async Task AMissingOrMalformedSettingIsRefusedNamingIt(string key, string? value, string message)
    {
        var settings = new Dictionary<string, string?>(Valid) { [key] = value };

        var refused = Assert.Throws<ProviderOptionsException>(() => AzureRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains(message);
    }

    // Building it asks Azure nothing: check builds it before anything is checked.
    [Test]
    public async Task ItBuildsTheProviderWithoutAskingAzure()
    {
        var configuration = Configuration(Valid);
        var catalogue = CatalogueOptions.Read(configuration, machineBound: false);

        var provider = AzureRegistration.Instance.Create(new ProviderContext(configuration, Path.GetTempPath(), new ListLogger(), catalogue));

        await Assert.That(provider.Kind).IsEqualTo("azure");
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
