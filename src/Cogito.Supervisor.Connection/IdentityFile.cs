using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// A weak host's identity and connection, <c>identity.json</c> in its data folder (ADR-0271): a node that is released
/// its store key at every start cannot keep in the store what it signs that request with. It is the one exception this
/// makes to <em>no plaintext secrets at rest</em> (ADR-0266): the identity key, protected only by the file's
/// permissions (<c>0600</c> where the system has them), and bounded by the platform, which refuses a disabled or
/// replaced node its key. A sealing host has no such file; its identity stays in its store.
/// </summary>
public static class IdentityFile
{
    public const string FileName = "identity.json";

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>The connection and identity saved in <paramref name="dataDirectory"/>, or <see langword="null"/> when there is no file.</summary>
    /// <exception cref="StoreKeyException">The file is there and is not an identity. The message never holds its content.</exception>
    public static (ConnectionKey Connection, IdentityKey Identity)? Read(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        var path = PathIn(dataDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var content = JsonSerializer.Deserialize(File.ReadAllBytes(path), IdentityFileJsonContext.Default.Content);
            if (content is { Connection: { } connection, PrivateKey: { Length: > 0 } privateKey } && ConnectionKey.TryParse(connection, out var key))
            {
                return (key, IdentityKey.FromPrivateKey(privateKey));
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            throw new StoreKeyException($"The identity file {path} cannot be read: it is damaged. Give the node a new connection key with --key.", exception);
        }

        throw new StoreKeyException($"The identity file {path} cannot be read: it is damaged. Give the node a new connection key with --key.");
    }

    /// <summary>
    /// Saves the connection and the identity, replacing what was there: written beside the file and moved over it, so
    /// that a crash leaves the old one or the new one, and readable by its owner alone where the system has such
    /// permissions.
    /// </summary>
    public static void Write(string dataDirectory, ConnectionKey connection, IdentityKey identity)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(identity);

        var path = PathIn(dataDirectory);
        var temporary = path + ".tmp";
        var content = JsonSerializer.SerializeToUtf8Bytes(
            new Content(connection.Encode(), identity.ExportPrivateKey()), IdentityFileJsonContext.Default.Content);

        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            // created with its permissions, so that the key is never in a file anyone else can read
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            // a file left by an earlier, interrupted write keeps the mode it had
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporary, path, overwrite: true);
    }

    internal sealed record Content(string? Connection, string? PrivateKey);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IdentityFile.Content))]
internal sealed partial class IdentityFileJsonContext : JsonSerializerContext
{
}
