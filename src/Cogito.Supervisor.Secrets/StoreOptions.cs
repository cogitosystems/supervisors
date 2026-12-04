using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Where a supervisor keeps its store (ADR-0035): <c>Store</c> (<c>--store</c>) is <c>file</c>, the default and
/// <c>secrets.dat</c> opened with a store key, or <c>keyvault</c>, the vault <c>StoreUri</c> (<c>--store-uri</c>)
/// names, which needs no store key.
/// </summary>
public static class StoreOptions
{
    /// <summary>The configuration value naming the store; <c>--store</c> on the command line.</summary>
    public const string StoreKey = "Store";

    /// <summary>The configuration value naming the vault of the store <c>keyvault</c>; <c>--store-uri</c> on the command line.</summary>
    public const string StoreUriKey = "StoreUri";

    /// <summary>The command-line switches a host maps onto the configuration values above.</summary>
    public static IReadOnlyDictionary<string, string> SwitchMappings { get; } = new Dictionary<string, string>
    {
        ["--store"] = StoreKey,
        ["--store-uri"] = StoreUriKey,
    };

    /// <summary>
    /// The vault <paramref name="configuration"/> keeps the store in, or none for the file store. <c>StoreUri</c> is read
    /// only with <c>keyvault</c>.
    /// </summary>
    /// <exception cref="StoreKeyException">
    /// The store named is neither, or <c>keyvault</c>'s <c>StoreUri</c> is missing or not a vault's address.
    /// </exception>
    public static Uri? Resolve(IConfiguration configuration)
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

        return vault;
    }
}
