using Cogito.Supervisor.Secrets.Aws;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>The aws provider's options (R2): a group, Secrets Manager as its store, and sizes in every environment.</summary>
public sealed class AwsRegistrationTests
{
    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["Aws:Group"] = "eu",
        ["Store"] = "secretsmanager",
        ["StoreUri"] = "https://secretsmanager.eu-west-1.amazonaws.com/",
        ["StoreName"] = "eu-1",
        ["Catalogue:Environments:0:Region"] = "eu-west-1",
        ["Catalogue:Environments:0:Sizes:0:Key"] = "small",
        ["Catalogue:Environments:0:Sizes:0:Type"] = "t3.medium",
        ["Catalogue:Environments:0:Sizes:1:Key"] = "arm",
        ["Catalogue:Environments:0:Sizes:1:Type"] = "t4g.medium",
        ["Catalogue:Environments:0:Sizes:1:Default"] = "true",
    };

    [Test]
    public async Task ItIsACloudKindNamedAwsThatHoldsKeys()
    {
        await Assert.That(AwsRegistration.Instance.Kind).IsEqualTo("aws");
        await Assert.That(AwsRegistration.Instance.MachineBound).IsFalse();
        await Assert.That(AwsRegistration.Instance.HoldsKeys).IsTrue();
        await Assert.That(AwsRegistration.Instance.Connector.Provider).IsEqualTo("aws");
        await Assert.That(AwsRegistration.Instance.Connector.HoldsKeys).IsTrue();
    }

    // R18: its variant's store is Secrets Manager, through its registration.
    [Test]
    public async Task ItsStoreIsSecretsManager() =>
        await Assert.That(AwsRegistration.Instance.Stores.Single()).IsSameReferenceAs(SecretsManagerStoreKind.Instance);

    [Test]
    public async Task ValidOptionsAreTaken()
    {
        AwsRegistration.Instance.Validate(Configuration(Valid));

        var options = AwsOptions.Read(Configuration(Valid));
        await Assert.That(options.Group).IsEqualTo("eu");
        await Assert.That(options.InstanceProfile).IsEqualTo("cogito-eu-harness");
    }

    // Scenario: A missing group is refused at start
    [Test]
    [Arguments(null, "Aws:Group is not set")]
    [Arguments("", "Aws:Group is not set")]
    [Arguments("EU", "Aws:Group is 'EU'")]
    [Arguments("eu_west", "Aws:Group is 'eu_west'")]
    [Arguments("a-group-name-that-is-thirty-three", "Aws:Group is 'a-group-name-that-is-thirty-three'")]
    public async Task AMissingOrMalformedGroupIsRefusedNamingIt(string? group, string message)
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Aws:Group"] = group };

        var refused = Assert.Throws<ProviderOptionsException>(() => AwsRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains(message);
    }

    // Scenario: An aws supervisor with a file store is refused
    [Test]
    [Arguments(null)]
    [Arguments("file")]
    [Arguments("keyvault")]
    public async Task AStoreThatIsNotSecretsManagerIsRefused(string? store)
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Store"] = store };

        var refused = Assert.Throws<ProviderOptionsException>(() => AwsRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains("Store=secretsmanager");
        await Assert.That(refused.Message).Contains("StoreUri");
    }

    [Test]
    public async Task AnEnvironmentWithNoSizesIsRefused()
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Catalogue:Environments:1:Region"] = "eu-central-1" };

        var refused = Assert.Throws<ProviderOptionsException>(() => AwsRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains("eu-central-1 lists no sizes");
        await Assert.That(refused.Message).Contains("t4g.medium");
    }

    // Building it asks AWS nothing: check builds it before anything is checked.
    [Test]
    public async Task ItBuildsTheProviderWithoutAskingAws()
    {
        var configuration = Configuration(Valid);
        var catalogue = CatalogueOptions.Read(configuration, machineBound: false);

        var provider = AwsRegistration.Instance.Create(new ProviderContext(configuration, Path.GetTempPath(), new ListLogger(), catalogue));

        await Assert.That(provider.Kind).IsEqualTo("aws");
        await Assert.That(provider).IsAssignableTo<IMachineProvider>();
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
