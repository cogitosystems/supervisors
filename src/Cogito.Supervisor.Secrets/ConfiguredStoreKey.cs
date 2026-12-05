using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// The key source <c>configuration</c> (ADR-0263): the configuration value <c>StoreKey</c>, from user secrets in
/// Development or an environment variable an orchestrator injects. Outside Development it warns that the key is only
/// as safe as its configuration.
/// </summary>
public sealed class ConfiguredStoreKey : IStoreKeySource
{
    private readonly string? value;
    private readonly bool isDevelopment;
    private readonly ILogger logger;

    /// <param name="value">The configuration value <c>StoreKey</c>, or <see langword="null"/> when it is not set.</param>
    public ConfiguredStoreKey(string? value, bool isDevelopment, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        this.value = value;
        this.isDevelopment = isDevelopment;
        this.logger = logger;
    }

    /// <inheritdoc />
    public string Description => $"configuration (the value {StoreKeyOptions.StoreKeyKey})";

    /// <inheritdoc />
    public string? Protection => KeyProtection.Configuration;

    /// <inheritdoc />
    public byte[] Read(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(this.value))
        {
            throw new StoreKeyException(
                $"The key source configuration found no {StoreKeyOptions.StoreKeyKey}: set it in user secrets in Development, or as the environment variable {StoreKeyOptions.StoreKeyKey} elsewhere.");
        }

        var key = StoreKeys.Parse(this.value, this.Description);

        if (!this.isDevelopment)
        {
            this.logger.LogWarning(
                "The store key comes from configuration ({Setting}): it is only as safe as wherever that configuration is kept.",
                StoreKeyOptions.StoreKeyKey);
        }

        return key;
    }
}
