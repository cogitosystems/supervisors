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

    /// <summary>
    /// R2: <c>Azure:Subscription</c> and <c>Azure:ResourceGroup</c> are set, and every environment in
    /// <c>Catalogue:Environments</c> lists at least one size (ADR-0034).
    /// </summary>
    /// <exception cref="ProviderOptionsException">Something else, naming the setting or the environment and what to write.</exception>
    public override void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        AzureOptions.Read(configuration);

        foreach (var environment in configuration.GetSection(CatalogueOptions.Section).GetSection("Environments").GetChildren())
        {
            if (!environment.GetSection("Sizes").GetChildren().Any())
            {
                var key = environment["Key"] is { Length: > 0 } named ? named.Trim() : $"Catalogue:Environments:{environment.Key}";
                throw new ProviderOptionsException(
                    $"The environment {key} lists no sizes: the azure provider offers only the VM sizes an environment lists. List them under its Sizes, each with its Type, an Azure VM size such as Standard_B2s (ADR-0034).");
            }
        }
    }

    public override IHarnessProvider Create(ProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = AzureOptions.Read(context.Configuration);
        var cloud = new ArmAzureCloud(options, context.Loggers.CreateLogger<ArmAzureCloud>());
        return new AzureProvider(cloud, context, options, new AzureSizes(cloud, TimeProvider.System), context.Loggers.CreateLogger<AzureProvider>());
    }
}
