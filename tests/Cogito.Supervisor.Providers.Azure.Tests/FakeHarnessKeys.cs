namespace Cogito.Supervisor.Providers.Azure.Tests;

// The supervisor's vault's harness keys, as the provider sees them through IHarnessKeys (feature 0031): those there, those
// deleted and kept for recovery, and every call in order, beside FakeAzureCloud's.
internal sealed class FakeHarnessKeys(FakeAzureCloud cloud) : IHarnessKeys
{
    public const string VaultName = "cogito-vault";

    public const string VaultId = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/supervisor/providers/Microsoft.KeyVault/vaults/cogito-vault";

    public Uri Vault { get; } = new($"https://{VaultName}.vault.azure.net/");

    // The harnesses with a key in the vault.
    public HashSet<string> Keys { get; } = [];

    // Each harness's key's value, made with it and kept through a deletion and recovery.
    public Dictionary<string, string> Values { get; } = [];

    // The harnesses whose keys were read, in order.
    public List<string> Read { get; } = [];

    // The harnesses whose key is deleted and may be recovered.
    public HashSet<string> Deleted { get; } = [];

    // What each EnsureAsync found, in order.
    public List<HarnessKey> Ensured { get; } = [];

    // What EnsureAsync throws: the vault refusing.
    public Exception? Failure { get; set; }

    public Task<HarnessKey> EnsureAsync(string harness, CancellationToken ct)
    {
        this.Record(nameof(this.EnsureAsync));
        if (this.Failure is { } failure)
        {
            throw failure;
        }

        var key = this.Keys.Contains(harness) ? HarnessKey.Kept : this.Deleted.Remove(harness) ? HarnessKey.Recovered : HarnessKey.Made;
        this.Keys.Add(harness);
        this.Values.TryAdd(harness, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        this.Ensured.Add(key);
        return Task.FromResult(key);
    }

    public Task<string> ReadAsync(string harness, CancellationToken ct)
    {
        this.Record(nameof(this.ReadAsync));
        this.Read.Add(harness);
        return this.Keys.Contains(harness)
            ? Task.FromResult(this.Values[harness])
            : throw new WorkFailedException($"Harness {harness}'s store key is not in the vault.");
    }

    public Task<bool> DeleteAsync(string harness, CancellationToken ct)
    {
        this.Record(nameof(this.DeleteAsync));
        if (!this.Keys.Remove(harness))
        {
            return Task.FromResult(false);
        }

        this.Deleted.Add(harness);
        return Task.FromResult(true);
    }

    // The call, in the cloud's calls, as Keys.<name>.
    private void Record(string name)
    {
        lock (cloud.Calls)
        {
            cloud.Calls.Add($"Keys.{name}");
        }
    }
}
