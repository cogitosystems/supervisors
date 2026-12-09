using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// A store a supervisor may keep its entries in other than <c>secrets.dat</c> (ADR-0035, ADR-0055): a cloud's vault,
/// named by <c>Store</c>, at the address <c>StoreUri</c> gives, each entry under <c>StoreName</c>. A variant gives the host
/// the kinds it opens through its provider's registration; the host opens <c>file</c> itself and carries no cloud.
/// </summary>
public abstract class SecretsStoreKind
{
    /// <summary>The name <c>Store</c> (<c>--store</c>) takes: <c>keyvault</c>, <c>secretsmanager</c>.</summary>
    public abstract string Name { get; }

    /// <summary>What its <c>StoreUri</c> looks like, for a person: <c>https://&lt;vault&gt;.vault.azure.net/</c>.</summary>
    public abstract string Address { get; }

    /// <summary>Checks that <paramref name="uri"/> is an address of this kind, before anything is read.</summary>
    /// <exception cref="StoreKeyException">It isn't; the message says what it must look like.</exception>
    public abstract void Validate(Uri uri);

    /// <summary>
    /// The kind as the supervisor's configuration sets it, before its address is checked: itself for a kind whose address
    /// says everything, another bound to its provider's setting for one whose doesn't (<c>secretmanager</c>'s project,
    /// <c>Gcp:Project</c>, feature 0051 R18).
    /// </summary>
    /// <exception cref="StoreKeyException">A setting it needs is missing or not one it can use.</exception>
    public virtual SecretsStoreKind For(IConfiguration configuration) => this;

    /// <summary>Opens the entries named <c>&lt;<paramref name="storeName"/>&gt;-&lt;entry&gt;</c> at <paramref name="uri"/>.</summary>
    /// <exception cref="StoreKeyException">The store can't be read; the message says which and why.</exception>
    public abstract ISecretsStore Open(Uri uri, string storeName);
}

/// <summary>
/// A store <c>Store</c> named, other than the file: its kind, its address (<c>StoreUri</c>), checked by the kind, and the
/// name the supervisor's entries are kept under (<c>StoreName</c>), each the secret <c>&lt;StoreName&gt;-&lt;entry&gt;</c>.
/// </summary>
public sealed record StoreChoice(SecretsStoreKind Kind, Uri Uri, string StoreName)
{
    /// <summary>What begins each of the supervisor's secrets in the store.</summary>
    public string Prefix => this.StoreName + "-";

    /// <summary>Opens it.</summary>
    /// <exception cref="StoreKeyException">The store can't be read.</exception>
    public ISecretsStore Open() => this.Kind.Open(this.Uri, this.StoreName);
}
