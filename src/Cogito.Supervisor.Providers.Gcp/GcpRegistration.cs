using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Secrets.Gcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

/// <summary>
/// The provider <c>gcp</c> as the host is given it (ADR-0008, ADR-0009): a cloud kind, not bound to a machine, whose
/// environments are Compute Engine regions, each listing the machine types it offers (ADR-0034). It takes no switches.
/// </summary>
public sealed class GcpRegistration : ProviderRegistration
{
    public const string Name = "gcp";

    public static readonly GcpRegistration Instance = new();

    private const string StoreRequired =
        "The gcp supervisor keeps its store and its harnesses' keys in Secret Manager: set Store=secretmanager, StoreUri (https://secretmanager.googleapis.com/) and StoreName (feature 0051 R18).";

    private GcpRegistration()
    {
    }

    public override string Kind => Name;

    public override bool MachineBound => false;

    /// <summary>It holds its harnesses' keys, in Secret Manager in the group's project (R14).</summary>
    public override bool HoldsKeys => true;

    /// <summary>Its store, Secret Manager (R18), which it gives the host (ADR-0055).</summary>
    public override IReadOnlyList<SecretsStoreKind> Stores { get; } = [SecretManagerStoreKind.Instance];

    /// <summary>
    /// R2: <c>Gcp:Project</c> is a project id, every environment in <c>Catalogue:Environments</c> lists at least one size
    /// (ADR-0034), and its store is Secret Manager, whose <c>StoreUri</c> and <c>StoreName</c> the host checks as it opens it.
    /// </summary>
    /// <exception cref="ProviderOptionsException">Something else, naming the setting or the environment and what to write.</exception>
    public override void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        GcpOptions.Read(configuration);

        if (!string.Equals(configuration[StoreOptions.StoreKey]?.Trim(), SecretManagerStoreKind.KindName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderOptionsException(StoreRequired);
        }

        foreach (var environment in configuration.GetSection(CatalogueOptions.Section).GetSection("Environments").GetChildren())
        {
            if (!environment.GetSection("Sizes").GetChildren().Any())
            {
                var key = environment["Region"] is { Length: > 0 } named ? named.Trim() : $"Catalogue:Environments:{environment.Key}";
                throw new ProviderOptionsException(
                    $"The environment {key} lists no sizes: the gcp provider offers only the machine types an environment lists. List them under its Sizes, each with its Type, a Compute Engine machine type such as e2-standard-2 (ADR-0034).");
            }
        }
    }

    // Google Cloud as the Application Default Credentials, the service account (ADR-0069); its harnesses' keys in the
    // project.
    public override IHarnessProvider Create(ProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = GcpOptions.Read(context.Configuration);
        var logger = context.Loggers.CreateLogger<GcpProvider>();
        var cloud = new GoogleGcpCloud(options, context.Loggers.CreateLogger<GoogleGcpCloud>());
        var ssh = new GcpSsh(cloud, new SshNetClient(), new OsLoginKeys(cloud, logger, TimeProvider.System), logger);
        return new GcpProvider(
            cloud,
            context,
            options,
            new GcpSizes(cloud, TimeProvider.System),
            new GcpZones(cloud, logger),
            ssh,
            new SecretManagerHarnessKeys(cloud, options),
            logger);
    }
}
