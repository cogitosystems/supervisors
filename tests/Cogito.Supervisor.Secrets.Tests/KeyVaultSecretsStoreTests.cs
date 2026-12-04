using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Cogito.Supervisor.Secrets.Azure;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// The store <c>keyvault</c> (feature 0009 R14, ADR-0035): each entry a secret of the supervisor's own vault, read whole
/// when it opens and written through; a vault the identity can't use stops it, naming the vault.
/// </summary>
public sealed class KeyVaultSecretsStoreTests
{
    private static readonly Uri Vault = new("https://cogito-test.vault.azure.net/");

    private static readonly string[] Entries =
        ["supervisor-private-key", "supervisor-platform-url", "supervisor-node-id", "supervisor-enrollment-token"];

    [Test]
    public async Task TheVaultHoldsEachEntryAsASecretOfItsName()
    {
        var vault = new FakeVault();
        var store = new KeyVaultSecretsStore(Vault, vault.At);

        foreach (var name in Entries)
        {
            store.Set(name, "value of " + name);
        }

        await Assert.That(vault.Address).IsEqualTo(Vault);
        await Assert.That(vault.Secrets.Keys).IsEquivalentTo(Entries);
        await Assert.That(vault.Secrets["supervisor-node-id"].Value).IsEqualTo("value of supervisor-node-id");
        await Assert.That(store.Names).IsEquivalentTo(Entries);
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("value of supervisor-node-id");
    }

    [Test]
    public async Task AReplacedContainerReadsTheSameEntriesBack()
    {
        var vault = new FakeVault();
        var first = new KeyVaultSecretsStore(Vault, vault.At);
        foreach (var name in Entries)
        {
            first.Set(name, "value of " + name);
        }

        var sets = vault.Sets;
        var again = new KeyVaultSecretsStore(Vault, vault.At);

        await Assert.That(again.Names).IsEquivalentTo(Entries);
        foreach (var name in Entries)
        {
            await Assert.That(again.Get(name)).IsEqualTo("value of " + name);
        }

        await Assert.That(vault.Sets).IsEqualTo(sets);
    }

    [Test]
    public async Task ItIsReadOnceWhenItOpens()
    {
        var vault = new FakeVault();
        vault.Secrets["supervisor-node-id"] = (true, "node");
        var store = new KeyVaultSecretsStore(Vault, vault.At);
        var reads = vault.Got.Count;

        _ = store.Get("supervisor-node-id");
        _ = store.Get("supervisor-node-id");
        _ = store.Names;

        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(vault.Got.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ADisabledSecretIsNotRead()
    {
        var vault = new FakeVault();
        vault.Secrets["supervisor-node-id"] = (true, "node");
        vault.Secrets["something-retired"] = (false, "old");

        var store = new KeyVaultSecretsStore(Vault, vault.At);

        await Assert.That(store.Names).IsEquivalentTo(["supervisor-node-id"]);
        await Assert.That(store.Get("something-retired")).IsNull();
        await Assert.That(vault.Got).DoesNotContain("something-retired");
    }

    [Test]
    public async Task ASetIsAVersionWrittenThrough()
    {
        var vault = new FakeVault();
        var store = new KeyVaultSecretsStore(Vault, vault.At);

        store.Set("supervisor-enrollment-token", "first");
        store.Set("supervisor-enrollment-token", "second");

        await Assert.That(vault.Sets).IsEqualTo(2);
        await Assert.That(vault.Secrets["supervisor-enrollment-token"].Value).IsEqualTo("second");
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo("second");
    }

    [Test]
    public async Task ARemoveDeletesTheSecret()
    {
        var vault = new FakeVault();
        vault.Secrets["supervisor-node-id"] = (true, "node");
        var store = new KeyVaultSecretsStore(Vault, vault.At);

        var removed = store.Remove("supervisor-node-id");
        var again = store.Remove("supervisor-node-id");

        await Assert.That(removed).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(vault.Deleted).IsEquivalentTo(["supervisor-node-id"]);
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
        await Assert.That(store.Names).IsEmpty();
    }

    [Test]
    [Arguments(401, "Unauthorized")]
    [Arguments(403, "Forbidden")]
    public async Task AVaultTheIdentityHasNoRoleOnIsRefusedNamingIt(int status, string code)
    {
        var vault = new FakeVault { OnList = new RequestFailedException(status, "Caller is not authorized", code, null) };

        var refusal = Refusal(() => new KeyVaultSecretsStore(Vault, vault.At));

        await Assert.That(refusal.Message).Contains("could not read the vault https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains($"{status} {code}");
        await Assert.That(refusal.Message).Contains("Key Vault Secrets Officer");
        await Assert.That(refusal.Message).DoesNotContain("Caller is not authorized");
    }

    [Test]
    public async Task AVaultThatIsNotThereIsRefusedNamingIt()
    {
        var vault = new FakeVault { OnList = new RequestFailedException(404, "Not found", "NotFound", null) };

        var refusal = Refusal(() => new KeyVaultSecretsStore(Vault, vault.At));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("404 NotFound");
    }

    [Test]
    public async Task AVaultThatCannotBeReachedIsRefusedNamingIt()
    {
        var vault = new FakeVault
        {
            OnList = new AggregateException(
                "Retry failed after 4 tries.",
                new RequestFailedException(0, "No such host is known.", new HttpRequestException("No such host is known."))),
        };

        var refusal = Refusal(() => new KeyVaultSecretsStore(Vault, vault.At));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("could not be reached");
    }

    [Test]
    public async Task AnIdentityThatCannotBeUsedIsRefusedNamingTheVaultAndTheCredentialsError()
    {
        var vault = new FakeVault { OnList = new CredentialUnavailableException("No managed identity endpoint found.") };

        var refusal = Refusal(() => new KeyVaultSecretsStore(Vault, vault.At));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("No managed identity endpoint found.");
    }

    [Test]
    public async Task ASetTheIdentityMayNotWriteIsRefusedAndNotKept()
    {
        var vault = new FakeVault { OnSet = new RequestFailedException(403, "Caller is not authorized", "Forbidden", null) };
        var store = new KeyVaultSecretsStore(Vault, vault.At);

        var refusal = Refusal(() => store.Set("supervisor-node-id", "node"));

        await Assert.That(refusal.Message).Contains("could not write the vault https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("403 Forbidden");
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    private static StoreKeyException Refusal(Action action)
    {
        try
        {
            action();
        }
        catch (StoreKeyException ex)
        {
            return ex;
        }

        throw new InvalidOperationException("Expected a StoreKeyException and none was thrown.");
    }

    /// <summary>A vault of secrets, each enabled or not, standing where the client would call Key Vault.</summary>
    private sealed class FakeVault : SecretClient
    {
        public Dictionary<string, (bool Enabled, string Value)> Secrets { get; } = [];

        public Exception? OnList { get; init; }

        public Exception? OnSet { get; init; }

        public Uri? Address { get; private set; }

        public List<string> Got { get; } = [];

        public List<string> Deleted { get; } = [];

        public int Sets { get; private set; }

        public SecretClient At(Uri vault)
        {
            this.Address = vault;
            return this;
        }

        public override Pageable<SecretProperties> GetPropertiesOfSecrets(CancellationToken cancellationToken = default)
        {
            if (this.OnList is not null)
            {
                throw this.OnList;
            }

            var properties = this.Secrets.Select(secret => new SecretProperties(secret.Key) { Enabled = secret.Value.Enabled }).ToList();
            return Pageable<SecretProperties>.FromPages([Page<SecretProperties>.FromValues(properties, null, null!)]);
        }

        public override Response<KeyVaultSecret> GetSecret(string name, string? version = null, CancellationToken cancellationToken = default)
        {
            this.Got.Add(name);
            return this.Secrets.TryGetValue(name, out var secret)
                ? Response.FromValue(new KeyVaultSecret(name, secret.Value), null!)
                : throw new RequestFailedException(404, "A secret with (name/id) " + name + " was not found in this key vault.", "SecretNotFound", null);
        }

        public override Response<KeyVaultSecret> SetSecret(string name, string value, CancellationToken cancellationToken = default)
        {
            if (this.OnSet is not null)
            {
                throw this.OnSet;
            }

            this.Sets++;
            this.Secrets[name] = (true, value);
            return Response.FromValue(new KeyVaultSecret(name, value), null!);
        }

        public override DeleteSecretOperation StartDeleteSecret(string name, CancellationToken cancellationToken = default)
        {
            this.Deleted.Add(name);
            this.Secrets.Remove(name);
            return null!;
        }
    }
}
