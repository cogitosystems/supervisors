using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Where a supervisor keeps its store (ADR-0035): <c>Store</c> (<c>--store</c>) is <c>file</c>, the default and
/// <c>secrets.dat</c> opened with a store key, or <c>keyvault</c>, the vault <c>StoreUri</c> (<c>--store-uri</c>)
/// names, which needs no store key, and whose entries are named apart by <c>StoreName</c> (<c>--store-name</c>), so that
/// one vault holds an organization's supervisors' stores and their harnesses' keys (ADR-0046).
/// </summary>
public static partial class StoreOptions
{
    /// <summary>The configuration value naming the store; <c>--store</c> on the command line.</summary>
    public const string StoreKey = "Store";

    /// <summary>The configuration value naming the vault of the store <c>keyvault</c>; <c>--store-uri</c> on the command line.</summary>
    public const string StoreUriKey = "StoreUri";

    /// <summary>The configuration value naming the supervisor's entries apart in its vault; <c>--store-name</c> on the command line.</summary>
    public const string StoreNameKey = "StoreName";

    /// <summary>What no <c>StoreName</c> may be: a harness's key is the secret <c>harness-&lt;id&gt;</c> of the same vault (ADR-0046).</summary>
    public const string HarnessKeys = "harness";

    /// <summary>The command-line switches a host maps onto the configuration values above.</summary>
    public static IReadOnlyDictionary<string, string> SwitchMappings { get; } = new Dictionary<string, string>
    {
        ["--store"] = StoreKey,
        ["--store-uri"] = StoreUriKey,
        ["--store-name"] = StoreNameKey,
    };

    /// <summary>
    /// The vault <paramref name="configuration"/> keeps the store in, and the name its entries are kept under, or none for
    /// the file store. <c>StoreUri</c> and <c>StoreName</c> are read only with <c>keyvault</c>.
    /// </summary>
    /// <exception cref="StoreKeyException">
    /// The store named is neither, or <c>keyvault</c>'s <c>StoreUri</c> is missing or not a vault's address, or its
    /// <c>StoreName</c> is missing or not a name.
    /// </exception>
    public static VaultStore? Resolve(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var named = configuration[StoreKey]?.Trim();
        if (string.IsNullOrEmpty(named) || string.Equals(named, "file", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!string.Equals(named, "keyvault", StringComparison.OrdinalIgnoreCase))
        {
            throw new StoreKeyException($"'{named}' is not a store. --store takes file or keyvault.");
        }

        var uri = configuration[StoreUriKey]?.Trim();
        if (string.IsNullOrEmpty(uri))
        {
            throw new StoreKeyException(
                "The store keyvault needs --store-uri: the address of the supervisor's own Key Vault (https://<vault>.vault.azure.net/).");
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var vault) ||
            vault.Scheme != Uri.UriSchemeHttps ||
            vault.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(vault.Query) ||
            !string.IsNullOrEmpty(vault.Fragment) ||
            !string.IsNullOrEmpty(vault.UserInfo))
        {
            throw new StoreKeyException(
                "--store-uri is not a Key Vault's address: it must look like https://<vault>.vault.azure.net/.");
        }

        var name = configuration[StoreNameKey]?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new StoreKeyException(
                "The store keyvault needs --store-name: the name this supervisor's entries are kept under in the vault, which an organization's supervisors share (ADR-0046).");
        }

        if (name.Length > 24 || !Name().IsMatch(name) || name == HarnessKeys)
        {
            throw new StoreKeyException(
                $"--store-name is '{name}': it is 1 to 24 lower-case letters, digits and single hyphens, and not '{HarnessKeys}'.");
        }

        return new VaultStore(vault, name);
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Name();
}

/// <summary>
/// The store <c>keyvault</c>: the vault (<c>https://&lt;vault&gt;.vault.azure.net/</c>) and the name the supervisor's
/// entries are kept under, each the secret <c>&lt;Name&gt;-&lt;entry&gt;</c> (ADR-0046).
/// </summary>
public sealed record VaultStore(Uri Vault, string Name)
{
    /// <summary>What begins each of the supervisor's secrets in the vault.</summary>
    public string Prefix => this.Name + "-";
}
