using System.Runtime.Versioning;
using System.Security.Cryptography;
using Cogito.Extensions.Secrets;
using TUnit.Core.Enums;

namespace Cogito2.Shared.Secrets.Tests;

/// <summary>The source <c>dpapi</c>: a key made on first start and kept protected beside the store (R3). Windows only.</summary>
[RunOn(OS.Windows)]
[SupportedOSPlatform("windows")]
public sealed class DpapiStoreKeyTests : DataFolderTest
{
    private string KeyPath => Path.Combine(this.Folder, "secrets.key");

    [Test]
    public async Task TheFirstStartMakesAKeyAndKeepsNoPlaintextOfIt()
    {
        var key = new DpapiStoreKey().Read(this.Folder);

        await Assert.That(key.Length).IsEqualTo(32);
        await Assert.That(File.Exists(this.KeyPath)).IsTrue();

        var kept = File.ReadAllBytes(this.KeyPath);
        await Assert.That(kept.AsSpan().IndexOf(key)).IsEqualTo(-1);
        await Assert.That(System.Text.Encoding.UTF8.GetString(kept)).DoesNotContain(Convert.ToBase64String(key));
        await Assert.That(Directory.GetFiles(this.Folder).Length).IsEqualTo(1);
    }

    [Test]
    public async Task TheNextStartOpensTheSameStore()
    {
        using (var store = SecretStoreComposition.Open(this.Folder, new DpapiStoreKey()))
        {
            store.Set("supervisor-private-key", "kept");
        }

        using var again = SecretStoreComposition.Open(this.Folder, new DpapiStoreKey());

        await Assert.That(again.Get("supervisor-private-key")).IsEqualTo("kept");
    }

    [Test]
    public async Task ItWillNotMakeAKeyOverAnExistingStore()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x07)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        var before = File.ReadAllBytes(this.StorePath);

        var refusal = Refusal(() => new DpapiStoreKey().Read(this.Folder));

        await Assert.That(refusal.Message).Contains("will not make a new key over an existing store");
        await Assert.That(File.Exists(this.KeyPath)).IsFalse();
        await Assert.That(File.ReadAllBytes(this.StorePath).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task AKeyDpapiCannotOpenIsRefusedSayingWhoCould()
    {
        // What another user's or another machine's blob looks like to this one: something DPAPI will not unprotect.
        // The real thing needs a second Windows account, and is the spec's manual step 4.
        var foreign = ProtectedData.Protect(Key(0x09), "someone-else"u8.ToArray(), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(this.KeyPath, foreign);

        var refusal = Refusal(() => new DpapiStoreKey().Read(this.Folder));

        await Assert.That(refusal.Message).Contains("another Windows user or on another machine");
    }

    [Test]
    public async Task AProtectedFileThatHoldsNoKeyIsRefused()
    {
        File.WriteAllBytes(this.KeyPath, ProtectedData.Protect(new byte[5], "cogito-store-key"u8.ToArray(), DataProtectionScope.CurrentUser));

        var refusal = Refusal(() => new DpapiStoreKey().Read(this.Folder));

        await Assert.That(refusal.Message).Contains("does not hold a store key");
    }
}
