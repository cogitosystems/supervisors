using System.Security.Cryptography;

namespace Cogito.Supervisor.Secrets;

/// <summary>The store key's shape: 32 bytes, written as base64 wherever it is text.</summary>
public static class StoreKeys
{
    /// <summary>The key's length in bytes (AES-256).</summary>
    public const int Size = 32;

    /// <summary>The name of a node's secret store in its data folder.</summary>
    public const string StoreFileName = "secrets.dat";

    /// <summary>A new key from the system's random number generator.</summary>
    public static byte[] New() => RandomNumberGenerator.GetBytes(Size);

    /// <summary>The key <paramref name="base64"/> holds, surrounding whitespace ignored.</summary>
    /// <exception cref="StoreKeyException">It is not the base64 of 32 bytes. The message never holds the text.</exception>
    public static byte[] Parse(string base64) => Parse(base64, "its source");

    /// <summary>
    /// The key <paramref name="base64"/> holds, surrounding whitespace ignored, with <paramref name="source"/> named in
    /// the refusal.
    /// </summary>
    /// <exception cref="StoreKeyException">It is not the base64 of 32 bytes. The message never holds the text.</exception>
    public static byte[] Parse(string base64, string source)
    {
        ArgumentNullException.ThrowIfNull(base64);
        ArgumentException.ThrowIfNullOrEmpty(source);

        var text = base64.AsSpan().Trim();
        var buffer = new byte[Size + 1];
        try
        {
            if (Convert.TryFromBase64Chars(text, buffer, out var written) && written == Size)
            {
                return buffer.AsSpan(0, Size).ToArray();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }

        // Never echo the text: it is key material, or was meant to be.
        throw new StoreKeyException($"The store key from {source} is not a key: it must be the base64 of {Size} bytes.");
    }

    /// <summary>The path of the secret store in <paramref name="dataDirectory"/>.</summary>
    public static string StorePath(string dataDirectory) => Path.Combine(dataDirectory, StoreFileName);
}
