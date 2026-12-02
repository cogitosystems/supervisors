using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Settles a node's key source from its configuration (ADR-0263, ADR-0280): <c>KeySource</c> (<c>--key-source</c>)
/// names it, and it is required. Nothing is detected and nothing falls through to another source.
/// </summary>
public static class StoreKeyOptions
{
    /// <summary>The configuration value naming the source; <c>--key-source</c> on the command line.</summary>
    public const string KeySourceKey = "KeySource";

    /// <summary>The configuration value naming the Key Vault secret; <c>--key-source-uri</c> on the command line.</summary>
    public const string KeySourceUriKey = "KeySourceUri";

    /// <summary>The configuration value the source <c>configuration</c> reads.</summary>
    public const string StoreKeyKey = "StoreKey";

    /// <summary>The settings that held a store key before ADR-0263. Neither is read.</summary>
    private static readonly string[] Retired = ["EncryptionKey", "Gateway:StoreKey"];

    /// <summary>The command-line switches both hosts map onto the configuration values above.</summary>
    public static IReadOnlyDictionary<string, string> SwitchMappings { get; } = new Dictionary<string, string>
    {
        ["--key-source"] = KeySourceKey,
        ["--key-source-uri"] = KeySourceUriKey,
    };

    /// <summary>
    /// The key source <paramref name="configuration"/> names. <paramref name="extra"/> is asked first, so that a host
    /// adds <c>keyvault</c> from <c>Cogito.Supervisor.Secrets.Azure</c> without this library referencing it; answering
    /// <see langword="null"/> leaves the source to this library.
    /// </summary>
    /// <exception cref="StoreKeyException">No source is named, or the one named is unknown or cannot be used here.</exception>
    public static IStoreKeySource Resolve(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger logger,
        Func<StoreKeySource, IStoreKeySource?> extra) =>
        Resolve(configuration, environment, logger, extra, OperatingSystem.IsWindows());

    internal static IStoreKeySource Resolve(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger logger,
        Func<StoreKeySource, IStoreKeySource?> extra,
        bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(extra);

        var retired = Retired.Where(name => !string.IsNullOrWhiteSpace(configuration[name])).ToArray();
        foreach (var name in retired)
        {
            logger.LogWarning(
                "The setting {Retired} is no longer read. Name the store key's source with --key-source; the source 'configuration' reads {Setting}.",
                name,
                StoreKeyKey);
        }

        var named = configuration[KeySourceKey]?.Trim();
        if (string.IsNullOrEmpty(named))
        {
            throw new StoreKeyException($"No key source is named. Say where the secret store's key comes from with --key-source: {Names}.");
        }

        if (Parse(named) is not { } source)
        {
            throw new StoreKeyException($"'{named}' is not a key source. --key-source takes one of: {Names}.");
        }

        var resolved = extra(source) ?? source switch
        {
            StoreKeySource.Systemd => new SystemdCredentialStoreKey(configuration[SystemdCredentialStoreKey.CredentialsDirectoryVariable]),
            StoreKeySource.Dpapi => Dpapi(isWindows),
            StoreKeySource.Configuration => Configured(configuration, environment, logger, retired),
            _ => throw new StoreKeyException($"The key source {Name(source)} is not built into this program."),
        };

        logger.LogInformation("The secret store's key comes from the key source {KeySource}.", resolved.Description);
        return resolved;
    }

    private static string Names => string.Join(", ", Enum.GetValues<StoreKeySource>().Select(Name));

    private static string Name(StoreKeySource source) => source.ToString().ToLowerInvariant();

    private static StoreKeySource? Parse(string named)
    {
        foreach (var source in Enum.GetValues<StoreKeySource>())
        {
            if (string.Equals(Name(source), named, StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }
        }

        return null;
    }

    private static IStoreKeySource Dpapi(bool isWindows)
    {
        if (!isWindows || !OperatingSystem.IsWindows())
        {
            throw new StoreKeyException("The key source dpapi is Windows only. On Linux use systemd; in a container use keyvault or configuration.");
        }

        return new DpapiStoreKey();
    }

    private static ConfiguredStoreKey Configured(IConfiguration configuration, IHostEnvironment environment, ILogger logger, string[] retired)
    {
        var value = configuration[StoreKeyKey];
        if (string.IsNullOrWhiteSpace(value) && retired.Length > 0)
        {
            // The likeliest first start after ADR-0263: the key is still under its old name. Say so where it is read.
            throw new StoreKeyException(
                $"The key source configuration found no {StoreKeyKey}. {string.Join(" and ", retired)} is set but no longer read: give the key as {StoreKeyKey}.");
        }

        return new ConfiguredStoreKey(value, environment.IsDevelopment(), logger);
    }
}
