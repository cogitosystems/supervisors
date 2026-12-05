using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// The key source <c>dpapi</c> (ADR-0263), for development on Windows: on first start the process makes a key,
/// protects it with DPAPI for the current user and keeps the protected blob as <c>secrets.key</c> beside the store.
/// The key itself is never written. It will not make a new key over an existing store.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiStoreKey : IStoreKeySource
{
    /// <summary>The name of the protected key in the data folder.</summary>
    public const string KeyFileName = "secrets.key";

    private static ReadOnlySpan<byte> Entropy => "cogito-store-key"u8;

    /// <inheritdoc />
    public string Description => $"dpapi (the protected key {KeyFileName} in the data folder)";

    /// <inheritdoc />
    public string? Protection => KeyProtection.Account;

    /// <inheritdoc />
    public byte[] Read(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        var keyPath = Path.Combine(dataDirectory, KeyFileName);
        if (File.Exists(keyPath))
        {
            return Unprotect(keyPath);
        }

        var storePath = StoreKeys.StorePath(dataDirectory);
        if (File.Exists(storePath))
        {
            throw new StoreKeyException(
                $"The key source dpapi found a secret store at {storePath} and no {keyPath}: it will not make a new key over an existing store. Put back the {KeyFileName} the store was made with, or use another folder.");
        }

        var key = StoreKeys.New();
        var blob = ProtectedData.Protect(key, Entropy.ToArray(), DataProtectionScope.CurrentUser);

        // Whole or not at all: a half-written key would lock the store it is about to open.
        var temp = keyPath + ".tmp";
        try
        {
            Directory.CreateDirectory(dataDirectory);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(blob);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, keyPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new StoreKeyException($"The key source dpapi could not write {keyPath}: {ex.Message}", ex);
        }

        return key;
    }

    private static byte[] Unprotect(string keyPath)
    {
        byte[] key;
        try
        {
            key = ProtectedData.Unprotect(File.ReadAllBytes(keyPath), Entropy.ToArray(), DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException ex)
        {
            throw new StoreKeyException(
                $"The key source dpapi cannot open {keyPath}: it was protected by another Windows user or on another machine, or is damaged.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StoreKeyException($"The key source dpapi could not read {keyPath}: {ex.Message}", ex);
        }

        if (key.Length != StoreKeys.Size)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new StoreKeyException($"The key source dpapi opened {keyPath}, but it does not hold a store key.");
        }

        return key;
    }
}
