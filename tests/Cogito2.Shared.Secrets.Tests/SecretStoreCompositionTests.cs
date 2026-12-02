using Cogito.Extensions.Secrets;
using Microsoft.Extensions.DependencyInjection;

namespace Cogito2.Shared.Secrets.Tests;

/// <summary>The store is opened with the source's key at registration, and a wrong key is a refusal (R6).</summary>
public sealed class SecretStoreCompositionTests : DataFolderTest
{
    [Test]
    public async Task TheStoreIsOpenedWithTheSourcesKeyAndRegistered()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x21)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        using var provider = new ServiceCollection()
            .AddSecretStore(this.Folder, new FixedStoreKey(Key(0x21)))
            .BuildServiceProvider();

        await Assert.That(provider.GetRequiredService<ISecretsStore>().Get("supervisor-private-key")).IsEqualTo("kept");
    }

    [Test]
    public async Task AnEmptyFolderGetsANewStore()
    {
        using (var provider = new ServiceCollection().AddSecretStore(this.Folder, new FixedStoreKey(Key(0x21))).BuildServiceProvider())
        {
            provider.GetRequiredService<ISecretsStore>().Set("name", "value");
        }

        await Assert.That(File.Exists(this.StorePath)).IsTrue();
    }

    [Test]
    public async Task AKeyThatDoesNotOpenTheStoreIsRefusedNamingTheSourceAndNeverTheKey()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x21)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        var before = File.ReadAllBytes(this.StorePath);
        var wrong = Key(0x22);

        var refusal = Refusal(() => new ServiceCollection().AddSecretStore(this.Folder, new FixedStoreKey(wrong)));

        await Assert.That(refusal.Message).Contains("the test's own source");
        await Assert.That(refusal.Message).Contains("does not open the secret store");
        await Assert.That(refusal.ToString()).DoesNotContain(Convert.ToBase64String(wrong));
        await Assert.That(File.ReadAllBytes(this.StorePath).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task AKeyOfTheWrongLengthIsRefused()
    {
        var refusal = Refusal(() => new ServiceCollection().AddSecretStore(this.Folder, new FixedStoreKey(new byte[16])));

        await Assert.That(refusal.Message).Contains("the test's own source");
        await Assert.That(File.Exists(this.StorePath)).IsFalse();
    }

    [Test]
    public async Task ARefusalLeavesTheStoreFreeForTheRightKey()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x21)))
        {
            store.Set("name", "value");
        }

        Refusal(() => SecretStoreComposition.Open(this.Folder, new FixedStoreKey(Key(0x22))));

        using var opened = SecretStoreComposition.Open(this.Folder, new FixedStoreKey(Key(0x21)));
        await Assert.That(opened.Get("name")).IsEqualTo("value");
    }
}
