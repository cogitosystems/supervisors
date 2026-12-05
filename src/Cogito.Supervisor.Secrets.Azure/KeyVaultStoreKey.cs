using System.Security.Cryptography;
using global::Azure;
using global::Azure.Core;
using global::Azure.Identity;
using global::Azure.Security.KeyVault.Secrets;

namespace Cogito.Supervisor.Secrets.Azure;

/// <summary>
/// The key source <c>keyvault</c> (ADR-0265): the store key is an Azure Key Vault secret, named by its URI
/// (<c>https://&lt;vault&gt;.vault.azure.net/secrets/&lt;name&gt;</c>) and read at every start through the workload
/// identity. Nothing is kept beside the store. A missing secret is made, with a new key, only when there is no store
/// yet and the identity may set it.
/// </summary>
public sealed class KeyVaultStoreKey : IStoreKeySource
{
    private readonly Uri vault;
    private readonly string name;
    private readonly string? version;
    private readonly SecretClient client;

    /// <param name="secretUri">The secret's URI, as the Azure portal shows it, with or without a version.</param>
    /// <param name="credential">The identity that reads the secret, and creates it when it is missing.</param>
    /// <exception cref="StoreKeyException"><paramref name="secretUri"/> does not name a Key Vault secret.</exception>
    public KeyVaultStoreKey(Uri secretUri, TokenCredential credential)
        : this(secretUri, vault => new SecretClient(vault, credential ?? throw new ArgumentNullException(nameof(credential))))
    {
    }

    internal KeyVaultStoreKey(Uri secretUri, Func<Uri, SecretClient> client)
    {
        ArgumentNullException.ThrowIfNull(secretUri);
        ArgumentNullException.ThrowIfNull(client);

        if (!secretUri.IsAbsoluteUri ||
            secretUri.Scheme != Uri.UriSchemeHttps ||
            !KeyVaultSecretIdentifier.TryCreate(secretUri, out var identifier) ||
            !secretUri.AbsolutePath.StartsWith("/secrets/", StringComparison.OrdinalIgnoreCase))
        {
            throw NotASecret();
        }

        this.vault = identifier.VaultUri;
        this.name = identifier.Name;
        this.version = string.IsNullOrEmpty(identifier.Version) ? null : identifier.Version;
        this.client = client(this.vault);
    }

    /// <inheritdoc />
    public string Description => $"keyvault (the secret '{this.name}' in {this.vault})";

    /// <inheritdoc />
    public string? Protection => KeyProtection.Vault;

    /// <summary>
    /// The source for the secret <paramref name="secretUri"/> names (<c>--key-source-uri</c>), read as the workload
    /// identity: a managed identity in Azure, the developer's Azure CLI sign-in locally. Nothing interactive.
    /// </summary>
    /// <exception cref="StoreKeyException"><paramref name="secretUri"/> is missing or does not name a Key Vault secret.</exception>
    public static KeyVaultStoreKey Create(string? secretUri)
    {
        if (string.IsNullOrWhiteSpace(secretUri))
        {
            throw new StoreKeyException(
                "The key source keyvault needs --key-source-uri: the URI of the Key Vault secret that holds the store key (https://<vault>.vault.azure.net/secrets/<name>).");
        }

        return Uri.TryCreate(secretUri.Trim(), UriKind.Absolute, out var uri) ? Create(uri) : throw NotASecret();
    }

    /// <summary>The source for the secret at <paramref name="secretUri"/>, read as the workload identity.</summary>
    /// <exception cref="StoreKeyException"><paramref name="secretUri"/> does not name a Key Vault secret.</exception>
    public static KeyVaultStoreKey Create(Uri secretUri) =>
        new(
            secretUri,
            new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeInteractiveBrowserCredential = true,
                ExcludeVisualStudioCredential = true,
            }));

    /// <inheritdoc />
    public byte[] Read(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        try
        {
            var secret = this.client.GetSecret(this.name, this.version, CancellationToken.None);
            return StoreKeys.Parse(secret.Value.Value, this.Description);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return this.MakeSecret(dataDirectory, ex);
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            throw this.Unavailable(ex);
        }
    }

    private static StoreKeyException NotASecret() =>
        new("--key-source-uri does not name a Key Vault secret: it must look like https://<vault>.vault.azure.net/secrets/<name>.");

    /// <summary>Makes the missing secret with a new key, when there is no store that an older key opened.</summary>
    private byte[] MakeSecret(string dataDirectory, RequestFailedException missing)
    {
        var storePath = StoreKeys.StorePath(dataDirectory);
        if (File.Exists(storePath))
        {
            throw new StoreKeyException(
                $"The key source keyvault found no secret '{this.name}' in {this.vault}, and there is already a secret store at {storePath}: the key it was made with is gone, and nothing was created.",
                missing);
        }

        if (this.version is not null)
        {
            throw new StoreKeyException(
                $"The key source keyvault found no version '{this.version}' of the secret '{this.name}' in {this.vault}: name the secret without a version, and nothing was created.",
                missing);
        }

        var key = StoreKeys.New();
        try
        {
            this.client.SetSecret(this.name, Convert.ToBase64String(key), CancellationToken.None);
            return key;
        }
        catch (RequestFailedException ex) when (ex.Status == 403)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new StoreKeyException(
                $"The key source keyvault found no secret '{this.name}' in {this.vault}, and this identity may not create it: create the secret, or grant the identity Key Vault Secrets Officer. ({ex.ErrorCode ?? "Forbidden"})",
                ex);
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            CryptographicOperations.ZeroMemory(key);
            throw this.Unavailable(ex);
        }
    }

    /// <summary>
    /// What the client throws when the vault or the identity cannot be used: a refused request, a failed credential,
    /// or, once its retries are spent on a vault it cannot reach, an <see cref="AggregateException"/> or a timeout.
    /// </summary>
    private static bool IsUnavailable(Exception ex) =>
        ex is RequestFailedException or AuthenticationFailedException or AggregateException or OperationCanceledException or IOException or HttpRequestException;

    /// <summary>
    /// Key Vault or the identity could not be used. A request's failure is told by its status and error code alone:
    /// its full message carries the response's headers and can carry its content.
    /// </summary>
    private StoreKeyException Unavailable(Exception ex)
    {
        var why = ex switch
        {
            RequestFailedException { Status: not 0 } request => $"it answered {request.Status} {request.ErrorCode}".TrimEnd(),
            AuthenticationFailedException => $"the credential failed: {ex.Message}",
            _ => $"it could not be reached ({ex.GetBaseException().GetType().Name})",
        };

        return new StoreKeyException(
            $"The key source keyvault could not read the secret '{this.name}' from the vault {this.vault}: {why}.", ex);
    }
}
