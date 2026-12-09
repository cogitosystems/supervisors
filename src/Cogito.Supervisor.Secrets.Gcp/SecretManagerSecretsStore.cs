using Grpc.Core;

namespace Cogito.Supervisor.Secrets.Gcp;

/// <summary>
/// The store <c>secretmanager</c> (feature 0051 R18, ADR-0053's twin): each entry is the secret
/// <c>&lt;StoreName&gt;-&lt;entry&gt;</c> in the group's project, replicated automatically, read as the supervisor's
/// service account. Every secret whose name begins with the supervisor's name is read once, when it opens, and held in
/// memory as the file store holds its entries; no other is read (another supervisor's, a harness's key). <see cref="Set"/>
/// writes through, making the secret labelled <c>cogito-store=&lt;StoreName&gt;</c> when it isn't there and adding a
/// version, the older ones destroyed; <see cref="Remove"/> deletes it. No store key: Secret Manager encrypts at rest, and
/// the project is the boundary (ADR-0069).
/// </summary>
public sealed class SecretManagerSecretsStore : ISecretsStore
{
    /// <summary>The label naming the store a secret is an entry of.</summary>
    public const string StoreLabel = "cogito-store";

    private readonly string project;
    private readonly string storeName;
    private readonly string prefix;
    private readonly ISecretManager manager;
    private readonly Dictionary<string, string> secrets = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Opens the store <paramref name="storeName"/> in <paramref name="project"/> through <paramref name="manager"/>.</summary>
    /// <exception cref="StoreKeyException">Secret Manager can't be listed or read; the message says which and why.</exception>
    internal SecretManagerSecretsStore(string project, string storeName, ISecretManager manager)
    {
        ArgumentException.ThrowIfNullOrEmpty(project);
        ArgumentException.ThrowIfNullOrEmpty(storeName);
        ArgumentNullException.ThrowIfNull(manager);

        this.project = project;
        this.storeName = storeName;
        this.prefix = storeName + "-";
        this.manager = manager;

        try
        {
            this.ReadAsync().GetAwaiter().GetResult();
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
    /// Opens the store <paramref name="storeName"/> in <paramref name="project"/> as the Application Default Credentials:
    /// the service account in Cloud Run, the developer's login locally.
    /// </summary>
    /// <exception cref="StoreKeyException">Secret Manager can't be reached, listed or read; the message says which and why.</exception>
    public static SecretManagerSecretsStore Open(string project, string storeName)
    {
        ISecretManager manager;
        try
        {
            manager = GoogleSecretManager.Create();
        }
        catch (InvalidOperationException ex)
        {
            // no Application Default Credentials
            throw new StoreKeyException($"The store secretmanager could not read Secret Manager in the project {project}: the credentials failed: {ex.Message}", ex);
        }

        return new SecretManagerSecretsStore(project, storeName, manager);
    }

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
    /// <exception cref="StoreKeyException">The service account may not write the secret, or Secret Manager can't be reached.</exception>
    public void Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (this.gate)
        {
            try
            {
                this.WriteAsync(this.prefix + name, value).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw this.Unavailable("write", ex);
            }

            this.secrets[name] = value;
        }
    }

    /// <inheritdoc />
    /// <exception cref="StoreKeyException">The service account may not delete the secret, or Secret Manager can't be reached.</exception>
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
                this.manager.DeleteAsync(this.project, this.prefix + name, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw this.Unavailable("write", ex);
            }

            return this.secrets.Remove(name);
        }
    }

    // The secrets whose names are the prefix and an entry, each read at its latest version; one with none is not an entry.
    private async Task ReadAsync()
    {
        await foreach (var name in this.manager.ListAsync(this.project, this.prefix, CancellationToken.None))
        {
            if (!name.StartsWith(this.prefix, StringComparison.Ordinal) || name.Length == this.prefix.Length)
            {
                continue;
            }

            if (await this.manager.ReadAsync(this.project, name, CancellationToken.None) is { } read)
            {
                this.secrets[name[this.prefix.Length..]] = read;
            }
        }
    }

    // A secret made with its label when it isn't there, then given its value as a new version.
    private async Task WriteAsync(string name, string value)
    {
        await this.manager.CreateAsync(this.project, name, new Dictionary<string, string> { [StoreLabel] = this.storeName }, CancellationToken.None);
        await this.manager.WriteAsync(this.project, name, value, CancellationToken.None);
    }

    /// <summary>What the client throws when Secret Manager or the service account can't be used: a refused or failed call.</summary>
    private static bool IsUnavailable(Exception ex) =>
        ex is RpcException or OperationCanceledException or IOException or HttpRequestException or InvalidOperationException;

    /// <summary>
    /// Secret Manager or the service account could not be used. A refusal is told by its status, and its detail, which
    /// names the permission and the resource and never a secret's value.
    /// </summary>
    private StoreKeyException Unavailable(string doing, Exception ex)
    {
        var why = ex switch
        {
            RpcException { StatusCode: StatusCode.PermissionDenied } refused =>
                $"it answered PERMISSION_DENIED ({refused.Status.Detail}): give the service account roles/secretmanager.admin on the project (ADR-0069)",
            RpcException { StatusCode: StatusCode.Unauthenticated } refused =>
                $"the credentials failed: {refused.Status.Detail}",
            RpcException { StatusCode: StatusCode.NotFound } refused =>
                $"it answered NOT_FOUND ({refused.Status.Detail}): is {this.project} the project's id, with Secret Manager's API enabled?",
            RpcException refused => $"it answered {refused.StatusCode} ({refused.Status.Detail})",
            InvalidOperationException invalid => $"the credentials failed: {invalid.Message}",
            _ => $"it could not be reached ({ex.GetBaseException().GetType().Name})",
        };

        return new StoreKeyException($"The store secretmanager could not {doing} Secret Manager in the project {this.project} for {this.prefix}*: {why}.", ex);
    }
}
