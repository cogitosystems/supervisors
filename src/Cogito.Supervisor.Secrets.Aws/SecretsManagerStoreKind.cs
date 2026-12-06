using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Secrets.Aws;

/// <summary>
/// The store <c>secretsmanager</c> (ADR-0053), as <c>aws</c>'s registration gives it the host (ADR-0055): Secrets Manager
/// in the region <c>StoreUri</c> names, <c>https://secretsmanager.&lt;region&gt;.amazonaws.com/</c>, opened as the task
/// role.
/// </summary>
public sealed partial class SecretsManagerStoreKind : SecretsStoreKind
{
    public const string KindName = "secretsmanager";

    public static readonly SecretsManagerStoreKind Instance = new();

    private SecretsManagerStoreKind()
    {
    }

    public override string Name => KindName;

    public override string Address => "https://secretsmanager.<region>.amazonaws.com/";

    /// <summary>The region of a Secrets Manager endpoint's address.</summary>
    /// <exception cref="StoreKeyException">It isn't one: https, <c>secretsmanager.&lt;region&gt;.amazonaws.com</c>, nothing after the host.</exception>
    public string RegionOf(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            Endpoint().Match(uri.Host) is not { Success: true } match)
        {
            throw new StoreKeyException($"--store-uri is not Secrets Manager's address in a region: it must look like {this.Address}, such as https://secretsmanager.eu-west-1.amazonaws.com/.");
        }

        return match.Groups["region"].Value;
    }

    /// <exception cref="StoreKeyException">It isn't a Secrets Manager endpoint's address.</exception>
    public override void Validate(Uri uri) => _ = this.RegionOf(uri);

    public override ISecretsStore Open(Uri uri, string storeName) =>
        SecretsManagerSecretsStore.Open(this.RegionOf(uri), storeName);

    // A region's name: eu-west-1, us-gov-west-1, ap-southeast-4.
    [GeneratedRegex(@"^secretsmanager\.(?<region>[a-z]{2}(-[a-z]+)+-[0-9]+)\.amazonaws\.com$")]
    private static partial Regex Endpoint();
}
