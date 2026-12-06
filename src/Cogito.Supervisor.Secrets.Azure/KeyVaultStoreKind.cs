namespace Cogito.Supervisor.Secrets.Azure;

/// <summary>
/// The store <c>keyvault</c> (ADR-0035, ADR-0046), as <c>azure</c>'s registration gives it the host (ADR-0055): the vault
/// <c>StoreUri</c> names, <c>https://&lt;vault&gt;.vault.azure.net/</c>, opened as the workload identity.
/// </summary>
public sealed class KeyVaultStoreKind : SecretsStoreKind
{
    public const string KindName = "keyvault";

    public static readonly KeyVaultStoreKind Instance = new();

    private KeyVaultStoreKind()
    {
    }

    public override string Name => KindName;

    public override string Address => "https://<vault>.vault.azure.net/";

    /// <exception cref="StoreKeyException">It isn't a vault's address: https, with nothing after the host.</exception>
    public override void Validate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new StoreKeyException($"--store-uri is not a Key Vault's address: it must look like {this.Address}.");
        }
    }

    public override ISecretsStore Open(Uri uri, string storeName)
    {
        this.Validate(uri);
        return KeyVaultSecretsStore.Open(new VaultStore(uri, storeName));
    }
}
