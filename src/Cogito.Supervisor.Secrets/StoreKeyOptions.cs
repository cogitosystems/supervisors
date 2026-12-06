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

    /// <summary>The key source a supervisor may no longer name: a Key Vault secret, removed with the host's cloud (ADR-0055).</summary>
    public const string RemovedKeyVault = "keyvault";

    /// <summary>What a supervisor naming <see cref="RemovedKeyVault"/> is told, as it stops (R20).</summary>
    public const string KeyVaultRemoved =
        "The key source keyvault is no longer supported (ADR-0055). Reinstall with --key-source cogito2 or systemd and a new connection key.";

    /// <summary>
    /// The configuration value saying how the installer sealed the source <c>systemd</c>'s credential, <c>hardware</c> or
    /// <c>disk</c>; <c>--key-protection</c> on the command line (ADR-0039). Read by that source alone.
    /// </summary>
    public const string KeyProtectionKey = "KeyProtection";

    /// <summary>The configuration value the source <c>configuration</c> reads.</summary>
    public const string StoreKeyKey = "StoreKey";

    /// <summary>The settings that held a store key before ADR-0263. Neither is read.</summary>
    private static readonly string[] Retired = ["EncryptionKey", "Gateway:StoreKey"];

    /// <summary>The command-line switches both hosts map onto the configuration values above.</summary>
    public static IReadOnlyDictionary<string, string> SwitchMappings { get; } = new Dictionary<string, string>
    {
        ["--key-source"] = KeySourceKey,
        ["--key-protection"] = KeyProtectionKey,
    };

    /// <summary>
    /// The key source <paramref name="configuration"/> names. <paramref name="extra"/> is asked first, so that a host
    /// adds <c>cogito2</c> from <c>Cogito.Supervisor.Connection</c> without this library referencing it; answering
    /// <see langword="null"/> leaves the source to this library. The source <c>keyvault</c>
    /// is refused, saying it is no longer supported (ADR-0055).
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

        if (string.Equals(named, RemovedKeyVault, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoreKeyException(KeyVaultRemoved);
        }

        if (Parse(named) is not { } source)
        {
            throw new StoreKeyException($"'{named}' is not a key source. --key-source takes one of: {Names}.");
        }

        var protection = Protection(configuration, source, logger);
        var resolved = extra(source) ?? source switch
        {
            StoreKeySource.Systemd => new SystemdCredentialStoreKey(configuration[SystemdCredentialStoreKey.CredentialsDirectoryVariable], protection),
            StoreKeySource.Dpapi => Dpapi(isWindows),
            StoreKeySource.Configuration => Configured(configuration, environment, logger, retired),
            _ => throw new StoreKeyException($"The key source {Name(source)} is not built into this program."),
        };

        if (resolved.Protection is { } protectedBy)
        {
            logger.LogInformation(
                "The secret store's key comes from the key source {KeySource}, protected by: {KeyProtection}.", resolved.Description, protectedBy);
        }
        else
        {
            logger.LogInformation("The secret store's key comes from the key source {KeySource}.", resolved.Description);
        }

        return resolved;
    }

    /// <summary>
    /// The source <paramref name="configuration"/> names, as the node reports it in <c>key_source</c> (ADR-0038): trimmed
    /// and lower-case, as <c>--key-source</c> takes it; <see langword="null"/> when none is named or the one named is not
    /// a source, which <see cref="Resolve(IConfiguration, IHostEnvironment, ILogger, Func{StoreKeySource, IStoreKeySource?})"/>
    /// refuses.
    /// </summary>
    public static string? NameOf(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return configuration[KeySourceKey]?.Trim() is { Length: > 0 } named && Parse(named) is { } source ? Name(source) : null;
    }

    /// <summary>
    /// What <c>KeyProtection</c> says protects the source <c>systemd</c>'s key (ADR-0039): <c>hardware</c> or
    /// <c>disk</c>. Anything else, or the setting with another source, is a warning and says nothing: it informs, and
    /// never stops a start.
    /// </summary>
    private static string? Protection(IConfiguration configuration, StoreKeySource source, ILogger logger)
    {
        var given = configuration[KeyProtectionKey]?.Trim();
        if (string.IsNullOrEmpty(given))
        {
            return null;
        }

        if (source != StoreKeySource.Systemd)
        {
            logger.LogWarning(
                "--key-protection is read only with the key source systemd, and the key source is {KeySource}: it is ignored.",
                Name(source));
            return null;
        }

        var value = given.ToLowerInvariant();
        if (value is KeyProtection.Hardware or KeyProtection.Disk)
        {
            return value;
        }

        logger.LogWarning(
            "--key-protection '{KeyProtection}' is not hardware or disk: the key source systemd reports no protection.", given);
        return null;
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
            throw new StoreKeyException("The key source dpapi is Windows only. On Linux use systemd; in a container use cogito2 or configuration.");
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
