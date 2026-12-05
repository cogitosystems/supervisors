using global::Azure;
using global::Azure.Core;
using global::Azure.Identity;
using global::Azure.Security.KeyVault.Secrets;

namespace Cogito.Supervisor.Secrets.Azure;

/// <summary>
/// The store <c>keyvault</c> (ADR-0035, ADR-0046): each entry is the secret <c>&lt;StoreName&gt;-&lt;entry&gt;</c> of a
/// vault an organization's supervisors share, read through the workload identity. Every enabled secret beginning with
/// the supervisor's name is read once, when it opens, and held in memory under its entry's name as the file store holds
/// its entries; no other is read (another supervisor's, a harness's key); <see cref="Set"/> writes through, a new version of the secret, and <see cref="Remove"/>
/// deletes it. No store key: the vault encrypts at rest, and the identity's role guards it.
/// </summary>
public sealed class KeyVaultSecretsStore : ISecretsStore
{
    private readonly Uri vault;
    private readonly string prefix;
    private readonly SecretClient client;
    private readonly Dictionary<string, string> secrets = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Opens the store <paramref name="store"/>, reading each enabled secret of it as <paramref name="credential"/>.</summary>
    /// <exception cref="StoreKeyException">The vault cannot be listed or read as the identity; the message names it.</exception>
    public KeyVaultSecretsStore(VaultStore store, TokenCredential credential)
        : this(store, address => new SecretClient(address, credential ?? throw new ArgumentNullException(nameof(credential))))
    {
    }

    internal KeyVaultSecretsStore(VaultStore store, Func<Uri, SecretClient> client)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(client);

        this.vault = store.Vault;
        this.prefix = store.Prefix;
        this.client = client(store.Vault);

        try
        {
            foreach (var properties in this.client.GetPropertiesOfSecrets(CancellationToken.None))
            {
                if (properties.Enabled != true || !properties.Name.StartsWith(this.prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                this.secrets[properties.Name[this.prefix.Length..]] = this.client.GetSecret(properties.Name, version: null, CancellationToken.None).Value.Value;
            }
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            throw this.Unavailable("read", ex);
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> Names
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.secrets.Keys];
            }
        }
    }

    /// <summary>
    /// Opens the store <paramref name="store"/> (<c>--store-uri</c>, <c>--store-name</c>) as the workload identity: a
    /// managed identity in Azure, the developer's Azure CLI sign-in locally. Nothing interactive.
    /// </summary>
    /// <exception cref="StoreKeyException">The vault cannot be listed or read as the identity; the message names it.</exception>
    public static KeyVaultSecretsStore Open(VaultStore store) =>
        Open(
            store,
            new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeInteractiveBrowserCredential = true,
                ExcludeVisualStudioCredential = true,
            }));

    /// <summary>Opens the store <paramref name="store"/>, reading each enabled secret of it as <paramref name="credential"/>.</summary>
    /// <exception cref="StoreKeyException">The vault cannot be listed or read as the identity; the message names it.</exception>
    public static KeyVaultSecretsStore Open(VaultStore store, TokenCredential credential) => new(store, credential);

    /// <inheritdoc />
    public string? Get(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        lock (this.gate)
        {
            return this.secrets.GetValueOrDefault(name);
        }
    }

    /// <inheritdoc />
    /// <exception cref="StoreKeyException">The identity may not write the vault, or it cannot be reached.</exception>
    public void Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (this.gate)
        {
            try
            {
                this.client.SetSecret(this.prefix + name, value, CancellationToken.None);
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw this.Unavailable("write", ex);
            }

            this.secrets[name] = value;
        }
    }

    /// <inheritdoc />
    /// <exception cref="StoreKeyException">The identity may not delete from the vault, or it cannot be reached.</exception>
    public bool Remove(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        lock (this.gate)
        {
            if (!this.secrets.ContainsKey(name))
            {
                return false;
            }

            try
            {
                // the deletion is started and not waited for: the secret is gone from reads at once
                this.client.StartDeleteSecret(this.prefix + name, CancellationToken.None);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // already gone from the vault
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw this.Unavailable("write", ex);
            }

            return this.secrets.Remove(name);
        }
    }

    /// <summary>
    /// What the client throws when the vault or the identity cannot be used, as <see cref="KeyVaultStoreKey"/> takes it:
    /// a refused request (401, 403, 404 among them), a failed credential, or a vault it cannot reach.
    /// </summary>
    private static bool IsUnavailable(Exception ex) =>
        ex is RequestFailedException or AuthenticationFailedException or AggregateException or OperationCanceledException or IOException or HttpRequestException;

    /// <summary>
    /// The vault or the identity could not be used. A request's failure is told by its status and error code alone: its
    /// full message carries the response's headers and can carry its content.
    /// </summary>
    private StoreKeyException Unavailable(string doing, Exception ex)
    {
        var why = ex switch
        {
            RequestFailedException { Status: 401 or 403 } request =>
                $"it answered {request.Status} {request.ErrorCode}".TrimEnd() + ": grant the identity Key Vault Secrets Officer on it",
            RequestFailedException { Status: not 0 } request => $"it answered {request.Status} {request.ErrorCode}".TrimEnd(),
            AuthenticationFailedException => $"the credential failed: {ex.Message}",
            _ => $"it could not be reached ({ex.GetBaseException().GetType().Name})",
        };

        return new StoreKeyException($"The store keyvault could not {doing} the vault {this.vault}: {why}.", ex);
    }
}
