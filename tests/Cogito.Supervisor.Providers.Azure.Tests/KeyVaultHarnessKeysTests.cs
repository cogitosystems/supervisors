using Azure;
using Azure.Security.KeyVault.Secrets;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>
/// A harness's store key in its supervisor's vault (feature 0031 R6, R10, ADR-0047): the secret harness-&lt;id&gt;, kept when
/// it is there, recovered when it was deleted, else made of 32 random bytes; never overwritten, its value never read; and
/// deleted on removal. What the vault refuses fails the work, naming the vault and never a key.
/// </summary>
public sealed class KeyVaultHarnessKeysTests
{
    private const string Harness = "14c7ad234fe94175a9b0d0e6bbde2973";

    private const string Secret = "harness-" + Harness;

    // A harness restored from Harness's archive, reading its key (feature 0036).
    private const string Restored = "5e0b9a7c3d2f41e8b6a4c2d0e8f6a4b2";

    private static readonly Uri Vault = new("https://cogito-vault.vault.azure.net/");

    [Test]
    public async Task ItsSecretIsNamedForTheHarnessInTheVault()
    {
        IHarnessKeys keys = new KeyVaultHarnessKeys(Vault, new FakeVault());

        await Assert.That(IHarnessKeys.NameOf(Harness)).IsEqualTo(Secret);
        await Assert.That(keys.VaultName).IsEqualTo("cogito-vault");
    }

    [Test]
    public async Task AKeyIsMadeOf32RandomBytesTaggedWithItsHarness()
    {
        var vault = new FakeVault();

        var made = await new KeyVaultHarnessKeys(Vault, vault).EnsureAsync(Harness, CancellationToken.None);

        await Assert.That(made).IsEqualTo(HarnessKey.Made);
        var key = vault.Secrets[Secret];
        await Assert.That(Convert.FromBase64String(key.Value).Length).IsEqualTo(32);
        await Assert.That(key.Properties.Tags[AzureProvider.HarnessTag]).IsEqualTo(Harness);
        await Assert.That(key.Properties.ContentType).IsEqualTo(KeyVaultHarnessKeys.ContentType);
    }

    [Test]
    public async Task EachHarnessIsMadeAKeyOfItsOwn()
    {
        var vault = new FakeVault();
        var keys = new KeyVaultHarnessKeys(Vault, vault);

        await keys.EnsureAsync(Harness, CancellationToken.None);
        await keys.EnsureAsync("0f8e3c1d2b4a59687766554433221100", CancellationToken.None);

        await Assert.That(vault.Secrets[Secret].Value).IsNotEqualTo(vault.Secrets["harness-0f8e3c1d2b4a59687766554433221100"].Value);
    }

    [Test]
    public async Task AKeyThatIsThereIsKeptAndNeverRead()
    {
        var vault = new FakeVault();
        vault.Secrets[Secret] = new KeyVaultSecret(Secret, "the harness's key");

        var kept = await new KeyVaultHarnessKeys(Vault, vault).EnsureAsync(Harness, CancellationToken.None);

        await Assert.That(kept).IsEqualTo(HarnessKey.Kept);
        await Assert.That(vault.Secrets[Secret].Value).IsEqualTo("the harness's key");
        await Assert.That(vault.Sets).IsEqualTo(0);
        await Assert.That(vault.ValuesRead).IsEqualTo(0);
    }

    // Feature 0010 R23: the key is read at an install, to be sealed to the harness's VM
    [Test]
    public async Task AKeyIsReadForAnInstall()
    {
        var vault = new FakeVault();
        vault.Secrets[Secret] = new KeyVaultSecret(Secret, "the harness's key");

        var read = await new KeyVaultHarnessKeys(Vault, vault).ReadAsync(Harness, Harness, CancellationToken.None);

        await Assert.That(read).IsEqualTo("the harness's key");
        await Assert.That(vault.ValuesRead).IsEqualTo(1);
    }

    // Feature 0036 R5. Scenario: A restore reads the key it names and makes none
    [Test]
    public async Task AnothersKeyThatIsThereIsRequiredAndNeitherMadeNorRead()
    {
        var vault = new FakeVault();
        vault.Secrets[Secret] = new KeyVaultSecret(Secret, "the archived harness's key");

        await new KeyVaultHarnessKeys(Vault, vault).RequireAsync(Restored, Harness, CancellationToken.None);

        await Assert.That(vault.Secrets.Keys).IsEquivalentTo([Secret]);
        await Assert.That(vault.Sets).IsEqualTo(0);
        await Assert.That(vault.ValuesRead).IsEqualTo(0);
    }

    // Feature 0036 R5. Scenario: A restore whose key was deleted is not recovered
    [Test]
    public async Task AnothersDeletedKeyFailsTheWorkAndIsNotRecovered()
    {
        var vault = new FakeVault();
        vault.Removed[Secret] = new KeyVaultSecret(Secret, "the archived harness's key");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => new KeyVaultHarnessKeys(Vault, vault).RequireAsync(Restored, Harness, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"Harness {Restored}'s store key, {Secret}, is deleted from the vault https://cogito-vault.vault.azure.net/: recover it to restore from it, and the platform's next attempt deploys.");
        await Assert.That(vault.Secrets).IsEmpty();
        await Assert.That(vault.Removed.Keys).IsEquivalentTo([Secret]);
    }

    // Feature 0036 R5. Scenario: A restore whose key is absent fails
    [Test]
    public async Task AnothersAbsentKeyFailsTheWorkAndIsNotMade()
    {
        var vault = new FakeVault();

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => new KeyVaultHarnessKeys(Vault, vault).RequireAsync(Restored, Harness, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"Harness {Restored}'s store key, {Secret}, is not in the vault https://cogito-vault.vault.azure.net/: copy it there under that name, and the platform's next attempt deploys.");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    // Feature 0036 R6: another's key gone before the install is not promised made again
    [Test]
    public async Task AnothersKeyGoneAtTheInstallSaysToCopyItThere()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => new KeyVaultHarnessKeys(Vault, new FakeVault()).ReadAsync(Restored, Harness, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"Harness {Restored}'s store key, {Secret}, is not in the vault https://cogito-vault.vault.azure.net/: copy it there under that name, and the platform's next attempt deploys.");
    }

    [Test]
    public async Task ADeletedKeyIsRecoveredAndNotMadeAgain()
    {
        var vault = new FakeVault();
        vault.Removed[Secret] = new KeyVaultSecret(Secret, "the harness's key");

        var recovered = await new KeyVaultHarnessKeys(Vault, vault).EnsureAsync(Harness, CancellationToken.None);

        await Assert.That(recovered).IsEqualTo(HarnessKey.Recovered);
        await Assert.That(vault.Secrets[Secret].Value).IsEqualTo("the harness's key");
        await Assert.That(vault.Sets).IsEqualTo(0);
    }

    [Test]
    public async Task ADeleteDeletesTheKeyAndSaysWhetherThereWasOne()
    {
        var vault = new FakeVault();
        vault.Secrets[Secret] = new KeyVaultSecret(Secret, "the harness's key");
        var keys = new KeyVaultHarnessKeys(Vault, vault);

        var deleted = await keys.DeleteAsync(Harness, CancellationToken.None);
        var again = await keys.DeleteAsync(Harness, CancellationToken.None);

        await Assert.That(deleted).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(vault.Secrets).IsEmpty();
        await Assert.That(vault.Removed.Keys).IsEquivalentTo([Secret]);
    }

    [Test]
    [Arguments(401, "Unauthorized")]
    [Arguments(403, "Forbidden")]
    public async Task AVaultThatRefusesTheIdentityFailsTheWorkNamingTheVaultAndTheRole(int status, string code)
    {
        var vault = new FakeVault { OnSet = new RequestFailedException(status, "Caller is not authorized", code, null) };

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => new KeyVaultHarnessKeys(Vault, vault).EnsureAsync(Harness, CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"The vault https://cogito-vault.vault.azure.net/ refused to keep harness {Harness}'s store key: {status} {code}: grant the supervisor's identity Key Vault Secrets Officer on it (ADR-0046).");
    }

    // SecretClient as the vault: its secrets, those deleted and recoverable, and what was set and read.
    private sealed class FakeVault : SecretClient
    {
        public Dictionary<string, KeyVaultSecret> Secrets { get; } = [];

        public Dictionary<string, KeyVaultSecret> Removed { get; } = [];

        public Exception? OnSet { get; init; }

        public int Sets { get; private set; }

        public int ValuesRead { get; private set; }

        public override AsyncPageable<SecretProperties> GetPropertiesOfSecretVersionsAsync(string name, CancellationToken cancellationToken = default) =>
            this.Secrets.TryGetValue(name, out var secret)
                ? AsyncPageable<SecretProperties>.FromPages([Page<SecretProperties>.FromValues([secret.Properties], null, null!)])
                : throw new RequestFailedException(404, "Not found", "SecretNotFound", null);

        public override Task<Response<KeyVaultSecret>> GetSecretAsync(string name, string? version = null, CancellationToken cancellationToken = default)
        {
            this.ValuesRead++;
            return this.Secrets.TryGetValue(name, out var secret)
                ? Task.FromResult(Response.FromValue(secret, null!))
                : throw new RequestFailedException(404, "Not found", "SecretNotFound", null);
        }

        public override Task<Response<DeletedSecret>> GetDeletedSecretAsync(string name, CancellationToken cancellationToken = default) =>
            this.Removed.ContainsKey(name)
                ? Task.FromResult(Response.FromValue(SecretModelFactory.DeletedSecret(new SecretProperties(name)), null!))
                : throw new RequestFailedException(404, "Not found", "SecretNotFound", null);

        public override Task<RecoverDeletedSecretOperation> StartRecoverDeletedSecretAsync(string name, CancellationToken cancellationToken = default)
        {
            this.Secrets[name] = this.Removed[name];
            this.Removed.Remove(name);
            return Task.FromResult<RecoverDeletedSecretOperation>(new Recovered(this.Secrets[name].Properties));
        }

        public override Task<Response<KeyVaultSecret>> SetSecretAsync(KeyVaultSecret secret, CancellationToken cancellationToken = default)
        {
            if (this.OnSet is not null)
            {
                throw this.OnSet;
            }

            this.Sets++;
            this.Secrets[secret.Name] = secret;
            return Task.FromResult(Response.FromValue(secret, null!));
        }

        public override Task<DeleteSecretOperation> StartDeleteSecretAsync(string name, CancellationToken cancellationToken = default)
        {
            if (!this.Secrets.Remove(name, out var secret))
            {
                throw new RequestFailedException(404, "Not found", "SecretNotFound", null);
            }

            this.Removed[name] = secret;
            return Task.FromResult<DeleteSecretOperation>(null!);
        }
    }

    private sealed class Recovered(SecretProperties properties) : RecoverDeletedSecretOperation
    {
        public override ValueTask<Response<SecretProperties>> WaitForCompletionAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Response.FromValue(properties, null!));
    }
}
