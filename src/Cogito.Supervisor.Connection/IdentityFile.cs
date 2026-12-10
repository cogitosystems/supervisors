using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Connection;

/// <summary>Where a weak host's identity was read from (Feature 0030, ADR-0045).</summary>
public enum IdentitySource
{
    /// <summary>The credential <c>identity</c> in <c>$CREDENTIALS_DIRECTORY</c>, sealed to the machine by <c>install</c>.</summary>
    Credential,

    /// <summary><c>identity.json</c> in the data folder, protected only by the file's permissions.</summary>
    File,
}

/// <summary>
/// A weak host's identity and connection (ADR-0271): a node that is released its store key at every start cannot keep
/// in the store what it signs that request with. An installed weak host has it sealed by <c>systemd-creds</c>, the
/// credential <c>identity</c> that its unit decrypts into <c>$CREDENTIALS_DIRECTORY</c> (Feature 0030, ADR-0045), and
/// it is read from there first. Otherwise it is <c>identity.json</c> in its data folder, as a supervisor run by hand or
/// installed before Feature 0030 keeps it: the one exception this makes to <em>no plaintext secrets at rest</em>
/// (ADR-0266), protected only by the file's permissions (<c>0600</c> where the system has them), and bounded by the
/// platform, which refuses a disabled or replaced node its key. Both hold the same JSON. A sealing host has neither; its
/// identity stays in its store.
/// </summary>
public static class IdentityFile
{
    public const string FileName = "identity.json";

    /// <summary>The credential's name, and so its file's in <c>$CREDENTIALS_DIRECTORY</c>.</summary>
    public const string CredentialName = "identity";

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>
    /// The connection and identity: the credential in <paramref name="credentialsDirectory"/> when there is one, else
    /// <c>identity.json</c> in <paramref name="dataDirectory"/>, with which it was; <see langword="null"/> when there is neither.
    /// </summary>
    /// <param name="credentialsDirectory">systemd's <c>$CREDENTIALS_DIRECTORY</c>, or <see langword="null"/> where there is none.</param>
    /// <exception cref="StoreKeyException">What is there is not an identity. The message never holds its content.</exception>
    public static (ConnectionKey Connection, IdentityKey Identity, IdentitySource Source)? Read(string dataDirectory, string? credentialsDirectory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        if (!string.IsNullOrWhiteSpace(credentialsDirectory))
        {
            var credential = Path.Combine(credentialsDirectory, CredentialName);
            if (File.Exists(credential))
            {
                var (connection, identity) = Parse(
                    credential,
                    $"The sealed identity {credential} cannot be read: it is damaged. Reinstall the supervisor with a connection key reissued in the web app ('sudo ./supervisor.sh uninstall', then install).");
                return (connection, identity, IdentitySource.Credential);
            }
        }

        var path = PathIn(dataDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        var (key, saved) = Parse(path, $"The identity file {path} cannot be read: it is damaged. Give the node a new connection key with --key.");
        return (key, saved, IdentitySource.File);
    }

    /// <summary>
    /// The content of an identity, as <see cref="Write"/> writes it and the installer seals it: the caller zeroes it once
    /// it is used.
    /// </summary>
    public static byte[] Serialize(ConnectionKey connection, IdentityKey identity)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(identity);

        return JsonSerializer.SerializeToUtf8Bytes(
            new Content(connection.Encode(), identity.ExportPrivateKey()), IdentityFileJsonContext.Default.Content);
    }

    /// <summary>
    /// Saves the connection and the identity, replacing what was there: written beside the file and moved over it, so
    /// that a crash leaves the old one or the new one, and readable by its owner alone where the system has such
    /// permissions.
    /// </summary>
    public static void Write(string dataDirectory, ConnectionKey connection, IdentityKey identity)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        var path = PathIn(dataDirectory);
        var temporary = path + ".tmp";
        var content = Serialize(connection, identity);

        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            // created with its permissions, so that the key is never in a file anyone else can read
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(content);
        }

        if (!OperatingSystem.IsWindows())
        {
            // a file left by an earlier, interrupted write keeps the mode it had
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static (ConnectionKey Connection, IdentityKey Identity) Parse(string path, string damaged)
    {
        try
        {
            var content = JsonSerializer.Deserialize(File.ReadAllBytes(path), IdentityFileJsonContext.Default.Content);
            if (content is { Connection: { } connection, PrivateKey: { Length: > 0 } privateKey } && ConnectionKey.TryParse(connection, null, out var key))
            {
                return (key, IdentityKey.FromPrivateKey(privateKey));
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            throw new StoreKeyException(damaged, exception);
        }

        throw new StoreKeyException(damaged);
    }

    internal sealed record Content(string? Connection, string? PrivateKey);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IdentityFile.Content))]
internal sealed partial class IdentityFileJsonContext : JsonSerializerContext
{
}
