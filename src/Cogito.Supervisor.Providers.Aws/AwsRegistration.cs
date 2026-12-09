using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Secrets.Aws;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws;

/// <summary>
/// The provider <c>aws</c> as the host is given it (ADR-0008, ADR-0009): a cloud kind, not bound to a machine, whose
/// environments are AWS regions, each listing the instance types it offers (ADR-0034). It takes no switches.
/// </summary>
public sealed class AwsRegistration : ProviderRegistration
{
    public const string Name = "aws";

    public static readonly AwsRegistration Instance = new();

    private const string StoreRequired =
        "The aws supervisor keeps its store and its harnesses' keys in Secrets Manager: set Store=secretsmanager, StoreUri (https://secretsmanager.<region>.amazonaws.com/) and StoreName (ADR-0053).";

    private AwsRegistration()
    {
    }

    public override string Kind => Name;

    public override bool MachineBound => false;

    /// <summary>It holds its harnesses' keys, in Secrets Manager in its store's region (ADR-0053).</summary>
    public override bool HoldsKeys => true;

    /// <summary>Its store, Secrets Manager (ADR-0053), which it gives the host (ADR-0055).</summary>
    public override IReadOnlyList<SecretsStoreKind> Stores { get; } = [SecretsManagerStoreKind.Instance];

    /// <summary>
    /// R2: <c>Aws:Group</c> is set, every environment in <c>Catalogue:Environments</c> lists at least one size
    /// (ADR-0034), and its store is Secrets Manager (ADR-0053), whose <c>StoreUri</c> and <c>StoreName</c> the host checks
    /// as it opens it.
    /// </summary>
    /// <exception cref="ProviderOptionsException">Something else, naming the setting or the environment and what to write.</exception>
    public override void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        AwsOptions.Read(configuration);

        if (!string.Equals(configuration[StoreOptions.StoreKey]?.Trim(), SecretsManagerStoreKind.KindName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderOptionsException(StoreRequired);
        }

        foreach (var environment in configuration.GetSection(CatalogueOptions.Section).GetSection("Environments").GetChildren())
        {
            if (!environment.GetSection("Sizes").GetChildren().Any())
            {
                var key = environment["Region"] is { Length: > 0 } named ? named.Trim() : $"Catalogue:Environments:{environment.Key}";
                throw new ProviderOptionsException(
                    $"The environment {key} lists no sizes: the aws provider offers only the instance types an environment lists. List them under its Sizes, each with its Type, an EC2 instance type such as t4g.medium (ADR-0034).");
            }
        }
    }

    // AWS as the SDK's default credentials, the task role (ADR-0050); its harnesses' keys in the store's region.
    public override IHarnessProvider Create(ProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = AwsOptions.Read(context.Configuration);
        var store = StoreOptions.Resolve(context.Configuration, this.Stores) ?? throw new ProviderOptionsException(StoreRequired);
        var keysRegion = SecretsManagerStoreKind.Instance.RegionOf(store.Uri);
        var cloud = new SdkAwsCloud(options, keysRegion, context.Loggers.CreateLogger<SdkAwsCloud>());
        var logger = context.Loggers.CreateLogger<AwsProvider>();
        var sizes = new AwsSizes(cloud, TimeProvider.System);
        return new AwsProvider(
            cloud,
            context,
            options,
            sizes,
            new AwsImages(cloud, options, logger, TimeProvider.System),
            new SecretsManagerHarnessKeys(cloud, options, keysRegion),
            logger);
    }
}
