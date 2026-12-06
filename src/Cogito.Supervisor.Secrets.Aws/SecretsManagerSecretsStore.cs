using Amazon;
using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;

namespace Cogito.Supervisor.Secrets.Aws;

/// <summary>
/// The store <c>secretsmanager</c> (ADR-0053): each entry is the secret <c>&lt;StoreName&gt;-&lt;entry&gt;</c> in the
/// store's region, read as the task role. Every secret whose name begins with the supervisor's name is read once, when it
/// opens, and held in memory as the file store holds its entries; no other is read (another supervisor's, a harness's
/// key). <see cref="Set"/> writes through, creating the secret tagged <c>cogito-store=&lt;StoreName&gt;</c> or putting a
/// new value, and <see cref="Remove"/> deletes it with no recovery window, so that a name can be written again at once.
/// No store key: Secrets Manager encrypts at rest, and the task role's policy guards it (ADR-0050).
/// </summary>
public sealed class SecretsManagerSecretsStore : ISecretsStore
{
    /// <summary>The tag naming the store a secret is an entry of.</summary>
    public const string StoreTag = "cogito-store";

    private readonly string region;
    private readonly string storeName;
    private readonly string prefix;
    private readonly IAmazonSecretsManager client;
    private readonly Dictionary<string, string> secrets = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Opens the store <paramref name="storeName"/> in <paramref name="region"/> through <paramref name="client"/>.</summary>
    /// <exception cref="StoreKeyException">Secrets Manager can't be listed or read as the role; the message says which and why.</exception>
    internal SecretsManagerSecretsStore(string region, string storeName, IAmazonSecretsManager client)
    {
        ArgumentException.ThrowIfNullOrEmpty(region);
        ArgumentException.ThrowIfNullOrEmpty(storeName);
        ArgumentNullException.ThrowIfNull(client);

        this.region = region;
        this.storeName = storeName;
        this.prefix = storeName + "-";
        this.client = client;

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
    /// Opens the store <paramref name="storeName"/> in <paramref name="region"/> as the SDK's default credentials: the
    /// task role in ECS, the developer's profile locally. Nothing interactive.
    /// </summary>
    /// <exception cref="StoreKeyException">Secrets Manager can't be listed or read as the role; the message says which and why.</exception>
    public static SecretsManagerSecretsStore Open(string region, string storeName) =>
        new(region, storeName, new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(region)));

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
    /// <exception cref="StoreKeyException">The role may not write the secret, or Secrets Manager can't be reached.</exception>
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
    /// <exception cref="StoreKeyException">The role may not delete the secret, or Secrets Manager can't be reached.</exception>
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
                this.client.DeleteSecretAsync(new DeleteSecretRequest { SecretId = this.prefix + name, ForceDeleteWithoutRecovery = true })
                    .GetAwaiter().GetResult();
            }
            catch (ResourceNotFoundException)
            {
                // already gone
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw this.Unavailable("write", ex);
            }

            return this.secrets.Remove(name);
        }
    }

    // Lists the secrets whose names begin with the prefix (Secrets Manager's name filter matches a prefix), then reads each
    // one that is exactly the prefix and an entry: a filter is case-insensitive and also matches words within a name.
    private async Task ReadAsync()
    {
        string? next = null;
        do
        {
            var page = await this.client.ListSecretsAsync(new ListSecretsRequest
            {
                Filters = [new Filter { Key = FilterNameStringType.Name, Values = [this.prefix] }],
                NextToken = next,
            });

            foreach (var secret in page.SecretList ?? [])
            {
                if (secret.Name is not { } name || !name.StartsWith(this.prefix, StringComparison.Ordinal) || name.Length == this.prefix.Length)
                {
                    continue;
                }

                var value = await this.client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = name });
                if (value.SecretString is { } read)
                {
                    this.secrets[name[this.prefix.Length..]] = read;
                }
            }

            next = page.NextToken;
        }
        while (!string.IsNullOrEmpty(next));
    }

    // A secret made with its tag, or, when it is there already, given a new value.
    private async Task WriteAsync(string name, string value)
    {
        try
        {
            await this.client.CreateSecretAsync(new CreateSecretRequest
            {
                Name = name,
                SecretString = value,
                Tags = [new Tag { Key = StoreTag, Value = this.storeName }],
            });
        }
        catch (ResourceExistsException)
        {
            await this.client.PutSecretValueAsync(new PutSecretValueRequest { SecretId = name, SecretString = value });
        }
    }

    /// <summary>
    /// What the client throws when Secrets Manager or the role can't be used: a refused request (access denied, a token
    /// for a region not enabled), credentials not found, or an endpoint it can't reach.
    /// </summary>
    private static bool IsUnavailable(Exception ex) =>
        ex is AmazonServiceException or AmazonClientException or OperationCanceledException or IOException or HttpRequestException;

    /// <summary>
    /// Secrets Manager or the role could not be used. A refusal is told by its status and error code, and its message,
    /// which names the action and the resource and never a secret's value.
    /// </summary>
    private StoreKeyException Unavailable(string doing, Exception ex)
    {
        var why = ex switch
        {
            AmazonServiceException { ErrorCode: "UnrecognizedClientException" or "InvalidClientTokenId" } refused =>
                $"it answered {(int)refused.StatusCode} {refused.ErrorCode}: is {this.region} a region enabled for the account?",
            AmazonServiceException { ErrorCode: "AccessDeniedException" } refused =>
                $"it answered {(int)refused.StatusCode} {refused.ErrorCode} ({refused.Message}): give the task role Secrets Manager's actions on {this.prefix}* (ADR-0050)",
            AmazonServiceException refused when refused.StatusCode != 0 =>
                $"it answered {(int)refused.StatusCode} {refused.ErrorCode} ({refused.Message})",
            AmazonClientException client when client.InnerException is HttpRequestException or IOException =>
                $"it could not be reached ({client.InnerException!.GetType().Name})",
            AmazonClientException client => $"the credentials failed: {client.Message}",
            _ => $"it could not be reached ({ex.GetBaseException().GetType().Name})",
        };

        return new StoreKeyException($"The store secretsmanager could not {doing} Secrets Manager in {this.region} for {this.prefix}*: {why}.", ex);
    }
}
