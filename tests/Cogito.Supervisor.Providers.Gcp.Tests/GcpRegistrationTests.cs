using Cogito.Supervisor.Secrets.Gcp;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>The gcp provider's options (R2): a project, Secret Manager as its store, and sizes in every environment.</summary>
public sealed class GcpRegistrationTests
{
    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["Gcp:Project"] = "cogito-test",
        ["Store"] = "secretmanager",
        ["StoreUri"] = "https://secretmanager.googleapis.com/",
        ["StoreName"] = "supervisor",
        ["Catalogue:Environments:0:Region"] = "europe-west6",
        ["Catalogue:Environments:0:Sizes:0:Key"] = "small",
        ["Catalogue:Environments:0:Sizes:0:Type"] = "e2-standard-2",
        ["Catalogue:Environments:0:Sizes:0:Default"] = "true",
    };

    [Test]
    public async Task ItIsACloudKindNamedGcpThatHoldsKeys()
    {
        await Assert.That(GcpRegistration.Instance.Kind).IsEqualTo("gcp");
        await Assert.That(GcpRegistration.Instance.MachineBound).IsFalse();
        await Assert.That(GcpRegistration.Instance.HoldsKeys).IsTrue();
        await Assert.That(GcpRegistration.Instance.Connector.Provider).IsEqualTo("gcp");
        await Assert.That(GcpRegistration.Instance.Connector.HoldsKeys).IsTrue();
    }

    [Test]
    public async Task ItsStoreIsSecretManager() =>
        await Assert.That(GcpRegistration.Instance.Stores.Single()).IsSameReferenceAs(SecretManagerStoreKind.Instance);

    [Test]
    public async Task ValidOptionsAreTaken()
    {
        GcpRegistration.Instance.Validate(Configuration(Valid));

        await Assert.That(GcpOptions.Read(Configuration(Valid)).Project).IsEqualTo("cogito-test");
    }

    // Scenario: The project is required
    [Test]
    [Arguments(null, "Gcp:Project is not set")]
    [Arguments("", "Gcp:Project is not set")]
    [Arguments("Cogito-Test", "Gcp:Project is 'Cogito-Test'")]
    [Arguments("123456789012", "Gcp:Project is '123456789012'")]
    [Arguments("a-project-id-that-is-thirty-one", "Gcp:Project is 'a-project-id-that-is-thirty-one'")]
    public async Task AMissingOrMalformedProjectIsRefusedNamingIt(string? project, string message)
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Gcp:Project"] = project };

        var refused = Assert.Throws<ProviderOptionsException>(() => GcpRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).StartsWith(message);
    }

    // Scenario: Another cloud's store is refused
    [Test]
    [Arguments("secretsmanager")]
    [Arguments("file")]
    [Arguments(null)]
    public async Task AnyStoreButSecretManagerIsRefused(string? store)
    {
        var settings = new Dictionary<string, string?>(Valid) { ["Store"] = store };

        var refused = Assert.Throws<ProviderOptionsException>(() => GcpRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).Contains("Store=secretmanager");
    }

    [Test]
    public async Task AnEnvironmentWithNoSizesIsRefusedNamingIt()
    {
        var settings = new Dictionary<string, string?>(Valid)
        {
            ["Catalogue:Environments:1:Region"] = "europe-west2",
            ["Catalogue:Environments:1:Name"] = "London",
        };

        var refused = Assert.Throws<ProviderOptionsException>(() => GcpRegistration.Instance.Validate(Configuration(settings)));

        await Assert.That(refused.Message).StartsWith("The environment europe-west2 lists no sizes");
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
