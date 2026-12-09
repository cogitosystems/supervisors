using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets.Gcp;

/// <summary>
/// The store <c>secretmanager</c> (feature 0051 R18), as <c>gcp</c>'s registration gives it the host (ADR-0055): Secret
/// Manager, whose one address is <c>https://secretmanager.googleapis.com/</c>, in the group's project, which its address
/// doesn't name: the kind is bound to <c>Gcp:Project</c> by <see cref="For"/> before it is opened (ADR-0069).
/// </summary>
public sealed partial class SecretManagerStoreKind : SecretsStoreKind
{
    public const string KindName = "secretmanager";

    /// <summary>The setting naming the group's project, which the provider acts in too (ADR-0069).</summary>
    public const string ProjectKey = "Gcp:Project";

    /// <summary>Secret Manager's address: global, its secrets replicated automatically.</summary>
    public static readonly Uri Endpoint = new("https://secretmanager.googleapis.com/");

    /// <summary>The kind, not yet bound to a project.</summary>
    public static readonly SecretManagerStoreKind Instance = new(null);

    private SecretManagerStoreKind(string? project)
    {
        this.Project = project;
    }

    public override string Name => KindName;

    public override string Address => Endpoint.AbsoluteUri;

    /// <summary>The project its secrets are in; null until bound.</summary>
    public string? Project { get; }

    /// <summary>
    /// Whether <paramref name="project"/> is a project id: 6 to 30 lower-case letters, digits and hyphens, starting with a
    /// letter and not ending with a hyphen.
    /// </summary>
    public static bool IsProject(string? project) => project is not null && ProjectId().IsMatch(project);

    /// <summary>The kind bound to the project <c>Gcp:Project</c> names.</summary>
    /// <exception cref="StoreKeyException">It names none, or not a project id.</exception>
    public override SecretsStoreKind For(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var project = configuration[ProjectKey]?.Trim();
        return IsProject(project)
            ? new SecretManagerStoreKind(project)
            : throw new StoreKeyException($"The store {KindName} keeps its secrets in the project {ProjectKey} names: set it to the group's project's id (ADR-0069).");
    }

    /// <exception cref="StoreKeyException">It isn't Secret Manager's address.</exception>
    public override void Validate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            !string.Equals(uri.Host, Endpoint.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new StoreKeyException($"--store-uri is not Secret Manager's address: it is {this.Address}.");
        }
    }

    /// <exception cref="StoreKeyException">The kind isn't bound to a project, or Secret Manager can't be read there.</exception>
    public override ISecretsStore Open(Uri uri, string storeName)
    {
        this.Validate(uri);
        return this.Project is { } project
            ? SecretManagerSecretsStore.Open(project, storeName)
            : throw new StoreKeyException($"The store {KindName} keeps its secrets in the project {ProjectKey} names, and none is set (ADR-0069).");
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{4,28}[a-z0-9]$")]
    private static partial Regex ProjectId();
}
