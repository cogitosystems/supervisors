namespace Cogito.Supervisor.Secrets;

/// <summary>
/// The key source <c>systemd</c> (ADR-0263): the credential <c>store-key</c>, a file in <c>$CREDENTIALS_DIRECTORY</c>
/// that a unit's <c>LoadCredentialEncrypted=store-key:&lt;file&gt;</c> puts there, decrypted, for that service alone.
/// It can't tell how the credential was sealed, so its protection is what the unit says, <c>--key-protection</c>
/// (ADR-0039).
/// </summary>
public sealed class SystemdCredentialStoreKey : IStoreKeySource
{
    /// <summary>The environment variable systemd sets to the folder holding a unit's credentials.</summary>
    public const string CredentialsDirectoryVariable = "CREDENTIALS_DIRECTORY";

    /// <summary>The credential's name, and so its file's.</summary>
    public const string CredentialName = "store-key";

    private readonly string? credentialsDirectory;

    /// <param name="credentialsDirectory">systemd's <c>$CREDENTIALS_DIRECTORY</c>, or <see langword="null"/> where there is none.</param>
    /// <param name="protection">
    /// How the installer sealed the credential, <see cref="KeyProtection.Hardware"/> or <see cref="KeyProtection.Disk"/>;
    /// <see langword="null"/> when the unit doesn't say.
    /// </param>
    public SystemdCredentialStoreKey(string? credentialsDirectory, string? protection = null)
    {
        this.credentialsDirectory = string.IsNullOrWhiteSpace(credentialsDirectory) ? null : credentialsDirectory;
        this.Protection = protection;
    }

    /// <inheritdoc />
    public string Description => this.credentialsDirectory is null
        ? "systemd"
        : $"systemd (the credential '{CredentialName}' in {this.credentialsDirectory})";

    /// <inheritdoc />
    public string? Protection { get; }

    /// <inheritdoc />
    public byte[] Read(string dataDirectory)
    {
        const string Unit = $"its unit must load the credential '{CredentialName}' (LoadCredentialEncrypted={CredentialName}:<file>).";

        if (this.credentialsDirectory is null)
        {
            throw new StoreKeyException(
                $"The key source systemd found no {CredentialsDirectoryVariable}: this is not running as a systemd service with credentials, and {Unit}");
        }

        var credential = Path.Combine(this.credentialsDirectory, CredentialName);
        string text;
        try
        {
            text = File.ReadAllText(credential);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StoreKeyException($"The key source systemd found no credential at {credential}: {Unit}", ex);
        }

        return StoreKeys.Parse(text, this.Description);
    }
}
