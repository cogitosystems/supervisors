using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Where a supervisor keeps its store (ADR-0035, ADR-0055): <c>Store</c> (<c>--store</c>) is <c>file</c>, the default and
/// <c>secrets.dat</c> opened with a store key, or a store its variant has (<see cref="SecretsStoreKind"/>: a cloud's
/// vault), at the address <c>StoreUri</c> (<c>--store-uri</c>) gives, which needs no store key, and whose entries are
/// named apart by <c>StoreName</c> (<c>--store-name</c>), so that one vault holds an organization's supervisors' stores
/// and their harnesses' keys (ADR-0046).
/// </summary>
public static partial class StoreOptions
{
    /// <summary>The configuration value naming the store; <c>--store</c> on the command line.</summary>
    public const string StoreKey = "Store";

    /// <summary>The configuration value giving a vault store's address; <c>--store-uri</c> on the command line.</summary>
    public const string StoreUriKey = "StoreUri";

    /// <summary>The configuration value naming the supervisor's entries apart in its vault; <c>--store-name</c> on the command line.</summary>
    public const string StoreNameKey = "StoreName";

    /// <summary>The store every host has: <c>secrets.dat</c>, opened with a store key.</summary>
    public const string File = "file";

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
    /// The store <paramref name="configuration"/> names, of <paramref name="kinds"/>, with its address and the name its
    /// entries are kept under; or none for the file store. <c>StoreUri</c> and <c>StoreName</c> are read only with a
    /// store other than the file.
    /// </summary>
    /// <exception cref="StoreKeyException">
    /// The store named is none of the file and <paramref name="kinds"/>, or its <c>StoreUri</c> is missing or not an
    /// address of its kind, or its <c>StoreName</c> is missing or not a name.
    /// </exception>
    public static StoreChoice? Resolve(IConfiguration configuration, IReadOnlyList<SecretsStoreKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(kinds);

        var named = configuration[StoreKey]?.Trim();
        if (string.IsNullOrEmpty(named) || string.Equals(named, File, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (kinds.FirstOrDefault(kind => string.Equals(kind.Name, named, StringComparison.OrdinalIgnoreCase)) is not { } chosen)
        {
            throw new StoreKeyException(
                $"'{named}' is not a store this supervisor has: --store takes {string.Join(" or ", [File, .. kinds.Select(kind => kind.Name)])}.");
        }

        var uri = configuration[StoreUriKey]?.Trim();
        if (string.IsNullOrEmpty(uri))
        {
            throw new StoreKeyException($"The store {chosen.Name} needs --store-uri: its address ({chosen.Address}).");
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var address))
        {
            throw new StoreKeyException($"--store-uri is not an address of the store {chosen.Name}: it must look like {chosen.Address}.");
        }

        chosen = chosen.For(configuration);
        chosen.Validate(address);

        var name = configuration[StoreNameKey]?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new StoreKeyException(
                $"The store {chosen.Name} needs --store-name: the name this supervisor's entries are kept under in it, which an organization's supervisors share (ADR-0046).");
        }

        if (name.Length > 24 || !Name().IsMatch(name) || name == HarnessKeys)
        {
            throw new StoreKeyException(
                $"--store-name is '{name}': it is 1 to 24 lower-case letters, digits and single hyphens, and not '{HarnessKeys}'.");
        }

        return new StoreChoice(chosen, address, name);
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Name();
}

/// <summary>
/// A vault store, as a kind opens it: the vault's address and the name the supervisor's entries are kept under, each the
/// secret <c>&lt;Name&gt;-&lt;entry&gt;</c> (ADR-0046).
/// </summary>
public sealed record VaultStore(Uri Vault, string Name)
{
    /// <summary>What begins each of the supervisor's secrets in the vault.</summary>
    public string Prefix => this.Name + "-";
}
