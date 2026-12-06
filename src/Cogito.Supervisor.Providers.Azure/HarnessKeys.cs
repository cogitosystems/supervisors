using System.Security.Cryptography;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

namespace Cogito.Supervisor.Providers.Azure;

// The store keys of harnesses whose owners chose their supervisor's vault (feature 0031 R6, R10, ADR-0047): each the
// secret harness-<key name> of the vault the supervisor's store is in (ADR-0046), made by the supervisor, read by it
// alone, and sealed to the harness's machine at each install (ADR-0056). A key name is the harness, or the harness whose
// key a restored one reads (feature 0036, ADR-0059): 32 hexadecimal digits either way.
internal interface IHarnessKeys
{
    // The vault: https://<vault>.vault.azure.net/.
    Uri Vault { get; }

    // The vault's name, the first label of its address.
    string VaultName => this.Vault.Host.Split('.')[0];

    // The secret a key name's key is (key: 32 hexadecimal digits).
    static string NameOf(string key) => $"harness-{key}";

    // The harness's key kept as it is when there is one, recovered when it was deleted, or made: never overwritten.
    Task<HarnessKey> EnsureAsync(string harness, CancellationToken ct);

    // Another harness's key, which harness reads (feature 0036 R5): there, or the work fails naming it; one deleted is
    // never recovered, and none is made.
    Task RequireAsync(string harness, string key, CancellationToken ct);

    // The key's value, for one install of harness, to be sealed and forgotten; never logged.
    Task<string> ReadAsync(string harness, string key, CancellationToken ct);

    // The key deleted (the vault keeps it, soft-deleted, for its retention); false: there was none.
    Task<bool> DeleteAsync(string key, CancellationToken ct);
}

// What EnsureAsync found.
internal enum HarnessKey
{
    Kept,
    Recovered,
    Made,
}

// IHarnessKeys over Key Vault, as the supervisor's workload identity (Key Vault Secrets Officer on the vault, ADR-0046).
// What the vault refuses is a WorkFailedException naming it, and never carries a key.
internal sealed class KeyVaultHarnessKeys(Uri vault, SecretClient client) : IHarnessKeys
{
    // How many random bytes a key is (cogito2 ADR-0544): base64, as Setup's --store-key-sealed opens to (ADR-0056).
    public const int KeyBytes = 32;

    public const string ContentType = "application/octet-stream;base64";

    public KeyVaultHarnessKeys(Uri vault, TokenCredential credential)
        : this(vault, new SecretClient(vault, credential))
    {
    }

    public Uri Vault => vault;

    public Task<HarnessKey> EnsureAsync(string harness, CancellationToken ct) =>
        this.AskAsync($"keep harness {harness}'s store key", async () =>
        {
            var name = IHarnessKeys.NameOf(harness);
            if (await this.HasAsync(name, ct))
            {
                return HarnessKey.Kept;
            }

            if (await this.DeletedAsync(name, ct))
            {
                var recovery = await client.StartRecoverDeletedSecretAsync(name, ct);
                await recovery.WaitForCompletionAsync(ct);
                return HarnessKey.Recovered;
            }

            var key = new KeyVaultSecret(name, Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)));
            key.Properties.ContentType = ContentType;
            key.Properties.Tags[AzureProvider.HarnessTag] = harness;
            await client.SetSecretAsync(key, ct);
            return HarnessKey.Made;
        });

    public Task RequireAsync(string harness, string key, CancellationToken ct) =>
        this.AskAsync($"find harness {harness}'s store key", async () =>
        {
            var name = IHarnessKeys.NameOf(key);
            if (await this.HasAsync(name, ct))
            {
                return true;
            }

            throw await this.DeletedAsync(name, ct)
                ? new WorkFailedException($"Harness {harness}'s store key, {name}, is deleted from the vault {vault}: recover it to restore from it, and the platform's next attempt deploys.")
                : new WorkFailedException($"Harness {harness}'s store key, {name}, is not in the vault {vault}: copy it there under that name, and the platform's next attempt deploys.");
        });

    public Task<string> ReadAsync(string harness, string key, CancellationToken ct) =>
        this.AskAsync($"read harness {harness}'s store key", async () =>
        {
            try
            {
                return (await client.GetSecretAsync(IHarnessKeys.NameOf(key), version: null, ct)).Value.Value;
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                var then = key == harness ? "the next deploy makes it again" : "copy it there under that name, and the platform's next attempt deploys";
                throw new WorkFailedException($"Harness {harness}'s store key, {IHarnessKeys.NameOf(key)}, is not in the vault {vault}: {then}.", exception);
            }
        });

    public Task<bool> DeleteAsync(string key, CancellationToken ct) =>
        this.AskAsync($"delete the store key {IHarnessKeys.NameOf(key)}", async () =>
        {
            try
            {
                // started and not waited for: the secret is gone from reads at once
                await client.StartDeleteSecretAsync(IHarnessKeys.NameOf(key), ct);
                return true;
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                return false;
            }
        });

    // Whether the secret has a version, enabled or not; its value is never read.
    private async Task<bool> HasAsync(string name, CancellationToken ct)
    {
        try
        {
            await foreach (var _ in client.GetPropertiesOfSecretVersionsAsync(name, ct))
            {
                return true;
            }

            return false;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return false;
        }
    }

    private async Task<bool> DeletedAsync(string name, CancellationToken ct)
    {
        try
        {
            await client.GetDeletedSecretAsync(name, ct);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return false;
        }
    }

    // What the vault refused, as the action's failure: its status and code, never its content.
    private async Task<T> AskAsync<T>(string doing, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RequestFailedException exception)
        {
            var grant = exception.Status is 401 or 403 ? ": grant the supervisor's identity Key Vault Secrets Officer on it (ADR-0046)" : string.Empty;
            throw new WorkFailedException($"The vault {vault} refused to {doing}: {exception.Status} {exception.ErrorCode}".TrimEnd() + grant + ".", exception);
        }
        catch (AuthenticationFailedException exception)
        {
            throw new WorkFailedException($"The identity could not {doing} in the vault {vault}: {exception.Message.Split('\n', 2)[0].Trim()}", exception);
        }
    }
}
