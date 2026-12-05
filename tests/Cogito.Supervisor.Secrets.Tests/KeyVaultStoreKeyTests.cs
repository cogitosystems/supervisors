using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Cogito.Supervisor.Secrets.Azure;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>The source <c>keyvault</c>: the key is a Key Vault secret, made only when there is no store yet (R4, ADR-0265).</summary>
public sealed class KeyVaultStoreKeyTests : DataFolderTest
{
    private static readonly Uri Secret = new("https://cogito-test.vault.azure.net/secrets/supervisor-store-key");

    [Test]
    public async Task TheSecretsValueIsTheKey()
    {
        var key = Key(0x71);
        var vault = new FakeVault { Value = Convert.ToBase64String(key) };

        var read = Source(vault).Read(this.Folder);

        await Assert.That(read.SequenceEqual(key)).IsTrue();
        await Assert.That(vault.Address).IsEqualTo(new Uri("https://cogito-test.vault.azure.net/"));
        await Assert.That(vault.Got.Single()).IsEqualTo("supervisor-store-key");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    public async Task AMissingSecretIsCreatedWithANewKeyWhenThereIsNoStore()
    {
        var vault = new FakeVault();

        var read = Source(vault).Read(this.Folder);

        await Assert.That(read.Length).IsEqualTo(32);
        await Assert.That(vault.Sets).IsEqualTo(1);
        await Assert.That(vault.Value).IsEqualTo(Convert.ToBase64String(read));
        await Assert.That(Directory.GetFileSystemEntries(this.Folder)).IsEmpty();
    }

    [Test]
    public async Task TheCreatedSecretOpensTheStoreAgainOnTheNextStart()
    {
        var vault = new FakeVault();
        using (var store = SecretStoreComposition.Open(this.Folder, Source(vault)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        using var again = SecretStoreComposition.Open(this.Folder, Source(vault));

        await Assert.That(again.Get("supervisor-private-key")).IsEqualTo("kept");
        await Assert.That(vault.Sets).IsEqualTo(1);
    }

    [Test]
    public async Task AMissingSecretWithAStoreIsRefusedNamingTheSecretAndCreatesNothing()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x72)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        var vault = new FakeVault();

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("'supervisor-store-key'");
        await Assert.That(refusal.Message).Contains("nothing was created");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    public async Task AnIdentityThatMayNotCreateTheSecretIsRefusedNamingIt()
    {
        var vault = new FakeVault { OnSet = new RequestFailedException(403, "Caller is not authorized", "Forbidden", null) };

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("'supervisor-store-key'");
        await Assert.That(refusal.Message).Contains("may not create it");
        await Assert.That(refusal.Message).Contains("Key Vault Secrets Officer");
    }

    [Test]
    public async Task AnIdentityThatMayNotReadTheSecretIsRefusedNamingTheVault()
    {
        var vault = new FakeVault { OnGet = new RequestFailedException(403, "Caller is not authorized", "Forbidden", null) };

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("403 Forbidden");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    public async Task AVaultThatCannotBeReachedIsRefusedNamingTheVault()
    {
        var unreachable = new AggregateException(
            "Retry failed after 4 tries.",
            new RequestFailedException(0, "No such host is known.", new HttpRequestException("No such host is known.")));
        var vault = new FakeVault { OnGet = unreachable };

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("could not be reached");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    public async Task AnIdentityThatCannotBeUsedIsRefusedNamingTheVaultAndTheCredentialsError()
    {
        var vault = new FakeVault { OnGet = new CredentialUnavailableException("No managed identity endpoint found.") };

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(refusal.Message).Contains("No managed identity endpoint found.");
    }

    [Test]
    public async Task ASecretThatIsNotAKeyIsRefusedWithoutItsValue()
    {
        var vault = new FakeVault { Value = "certainly-not-a-key" };

        var refusal = Refusal(() => Source(vault).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("keyvault");
        await Assert.That(refusal.Message).DoesNotContain("certainly-not-a-key");
    }

    [Test]
    public async Task ANamedVersionIsReadAndNeverCreated()
    {
        var versioned = new Uri(Secret + "/0123456789abcdef0123456789abcdef");
        var vault = new FakeVault();

        var refusal = Refusal(() => new KeyVaultStoreKey(versioned, vault.At).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("0123456789abcdef0123456789abcdef");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task WithNoUriItAsksForOne(string? uri)
    {
        var refusal = Refusal(() => KeyVaultStoreKey.Create(uri));

        await Assert.That(refusal.Message).Contains("--key-source-uri");
    }

    [Test]
    [Arguments("supervisor-store-key")]
    [Arguments("http://cogito-test.vault.azure.net/secrets/supervisor-store-key")]
    [Arguments("https://cogito-test.vault.azure.net/")]
    [Arguments("https://cogito-test.vault.azure.net/keys/supervisor-store-key")]
    public async Task AUriThatNamesNoSecretIsRefused(string uri)
    {
        var refusal = Refusal(() => KeyVaultStoreKey.Create(uri));

        await Assert.That(refusal.Message).Contains("does not name a Key Vault secret");
    }

    [Test]
    public async Task ASecretsUriMakesASourceWithoutCallingTheVault()
    {
        var source = KeyVaultStoreKey.Create(Secret.ToString());

        await Assert.That(source.Description).Contains("'supervisor-store-key'");
        await Assert.That(source.Description).Contains("https://cogito-test.vault.azure.net/");
        await Assert.That(source.Protection).IsEqualTo(KeyProtection.Vault);
    }

    private static KeyVaultStoreKey Source(FakeVault vault) => new(Secret, vault.At);

    /// <summary>A vault holding at most one secret, standing where the client would call Key Vault.</summary>
    private sealed class FakeVault : SecretClient
    {
        public string? Value { get; set; }

        public Exception? OnGet { get; init; }

        public Exception? OnSet { get; init; }

        public Uri? Address { get; private set; }

        public List<string> Got { get; } = [];

        public int Sets { get; private set; }

        public SecretClient At(Uri vault)
        {
            this.Address = vault;
            return this;
        }

        public override Response<KeyVaultSecret> GetSecret(string name, string? version = null, CancellationToken cancellationToken = default)
        {
            this.Got.Add(name);
            if (this.OnGet is not null)
            {
                throw this.OnGet;
            }

            if (this.Value is null || version is not null)
            {
                throw new RequestFailedException(404, "A secret with (name/id) " + name + " was not found in this key vault.", "SecretNotFound", null);
            }

            return Response.FromValue(new KeyVaultSecret(name, this.Value), null!);
        }

        public override Response<KeyVaultSecret> SetSecret(string name, string value, CancellationToken cancellationToken = default)
        {
            if (this.OnSet is not null)
            {
                throw this.OnSet;
            }

            this.Sets++;
            this.Value = value;
            return Response.FromValue(new KeyVaultSecret(name, value), null!);
        }
    }
}
