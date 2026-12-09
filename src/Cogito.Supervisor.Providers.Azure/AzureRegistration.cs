using Azure.Identity;
using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Secrets.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

/// <summary>
/// The provider <c>azure</c> as the host is given it (ADR-0008, ADR-0009): a cloud kind, not bound to a machine, whose
/// environments are Azure regions, each listing the VM sizes it offers (ADR-0034). It takes no switches.
/// </summary>
public sealed class AzureRegistration : ProviderRegistration
{
    public const string Name = "azure";

    public static readonly AzureRegistration Instance = new();

    private AzureRegistration()
    {
    }

    public override string Kind => Name;

    public override bool MachineBound => false;

    /// <summary>It holds its harnesses' keys, in its store's vault (feature 0031, ADR-0046).</summary>
    public override bool HoldsKeys => true;

    /// <summary>Its store, the vault <c>keyvault</c> (ADR-0046), which it gives the host (ADR-0055).</summary>
    public override IReadOnlyList<SecretsStoreKind> Stores { get; } = [KeyVaultStoreKind.Instance];

    /// <summary>
    /// R2: <c>Azure:Subscription</c> and <c>Azure:ResourceGroup</c> are set, and every environment in
    /// <c>Catalogue:Environments</c> lists at least one size (ADR-0034); and its store is a vault (feature 0031 R4,
    /// ADR-0046), whose <c>StoreUri</c> and <c>StoreName</c> the host checks as it opens it.
    /// </summary>
    /// <exception cref="ProviderOptionsException">Something else, naming the setting or the environment and what to write.</exception>
    public override void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        AzureOptions.Read(configuration);

        if (!string.Equals(configuration[StoreOptions.StoreKey]?.Trim(), "keyvault", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderOptionsException(
                "The azure supervisor keeps its store and its harnesses' keys in a Key Vault: set Store=keyvault, StoreUri and StoreName (ADR-0046).");
        }

        foreach (var environment in configuration.GetSection(CatalogueOptions.Section).GetSection("Environments").GetChildren())
        {
            if (!environment.GetSection("Sizes").GetChildren().Any())
            {
                var key = environment["Region"] is { Length: > 0 } named ? named.Trim() : $"Catalogue:Environments:{environment.Key}";
                throw new ProviderOptionsException(
                    $"The environment {key} lists no sizes: the azure provider offers only the VM sizes an environment lists. List them under its Sizes, each with its Type, an Azure VM size such as Standard_B2s (ADR-0034).");
            }
        }
    }

    // Its harnesses' keys are in its store's vault (ADR-0046), reached as the same workload identity as Azure itself.
    public override IHarnessProvider Create(ProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = AzureOptions.Read(context.Configuration);
        var store = StoreOptions.Resolve(context.Configuration, this.Stores)
            ?? throw new ProviderOptionsException("The azure supervisor keeps its store and its harnesses' keys in a Key Vault: set Store=keyvault, StoreUri and StoreName (ADR-0046).");
        var credential = new DefaultAzureCredential();
        var cloud = new ArmAzureCloud(options, context.Loggers.CreateLogger<ArmAzureCloud>(), credential);
        return new AzureProvider(
            cloud,
            context,
            options,
            new AzureSizes(cloud, TimeProvider.System),
            new KeyVaultHarnessKeys(store.Uri, credential),
            context.Loggers.CreateLogger<AzureProvider>());
    }
}
