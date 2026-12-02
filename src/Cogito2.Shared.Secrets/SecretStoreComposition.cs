using System.Security.Cryptography;
using Cogito.Extensions.Secrets;
using Microsoft.Extensions.DependencyInjection;

namespace Cogito2.Shared.Secrets;

/// <summary>Opens a node's secret store with the key its key source gives (ADR-0263).</summary>
public static class SecretStoreComposition
{
    /// <summary>
    /// Reads the key from <paramref name="source"/>, opens the encrypted file store at <c>secrets.dat</c> in
    /// <paramref name="dataDirectory"/> with it, zeroes the key and registers the open store as
    /// <see cref="ISecretsStore"/>. The store is opened here, not on first use, so that a missing or wrong key stops
    /// the host before anything else starts. The container disposes the store once it has handed it out.
    /// </summary>
    /// <exception cref="StoreKeyException">The source has no key, or its key does not open the store.</exception>
    public static IServiceCollection AddSecretStore(this IServiceCollection services, string dataDirectory, IStoreKeySource source)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(source);

        var store = Open(dataDirectory, source);
        services.AddSingleton<ISecretsStore>(_ => store);
        return services;
    }

    /// <summary>The store in <paramref name="dataDirectory"/>, opened with <paramref name="source"/>'s key, which is then zeroed.</summary>
    /// <exception cref="StoreKeyException">The source has no key, or its key does not open the store.</exception>
    public static EncryptedFileSecretsStore Open(string dataDirectory, IStoreKeySource source)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(source);

        var path = StoreKeys.StorePath(dataDirectory);
        var key = source.Read(dataDirectory);
        try
        {
            if (key.Length != StoreKeys.Size)
            {
                throw new StoreKeyException($"The store key from {source.Description} is not a key: it must be {StoreKeys.Size} bytes.");
            }

            return EncryptedFileSecretsStore.Open(path, key);
        }
        catch (SecretsStoreException ex)
        {
            // The store's own message says which: a wrong key, a damaged file or a store already open. None holds the key.
            throw new StoreKeyException(
                $"The store key from {source.Description} does not open the secret store at {path}. {ex.Message}", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
