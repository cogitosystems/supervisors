namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>The source <c>systemd</c>: the credential <c>store-key</c> in the credentials directory (R2).</summary>
public sealed class SystemdCredentialStoreKeyTests : DataFolderTest
{
    [Test]
    public async Task TheCredentialIsTheKeyWhateverSurroundsIt()
    {
        var key = Key(0x31);
        File.WriteAllText(Path.Combine(this.Folder, "store-key"), Convert.ToBase64String(key) + "\n");

        var read = new SystemdCredentialStoreKey(this.Folder).Read(this.Folder);

        await Assert.That(read.SequenceEqual(key)).IsTrue();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task WithNoCredentialsDirectoryItSaysTheUnitMustLoadTheCredential(string? directory)
    {
        var refusal = Refusal(() => new SystemdCredentialStoreKey(directory).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("CREDENTIALS_DIRECTORY");
        await Assert.That(refusal.Message).Contains("must load the credential 'store-key'");
    }

    [Test]
    public async Task WithNoCredentialFileItSaysTheUnitMustLoadTheCredential()
    {
        var refusal = Refusal(() => new SystemdCredentialStoreKey(this.Folder).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("must load the credential 'store-key'");
        await Assert.That(refusal.Message).Contains("LoadCredentialEncrypted=store-key:");
    }

    [Test]
    public async Task ACredentialThatIsNotAKeyIsRefusedNamingTheSourceAndNotTheText()
    {
        File.WriteAllText(Path.Combine(this.Folder, "store-key"), "certainly-not-a-key");

        var refusal = Refusal(() => new SystemdCredentialStoreKey(this.Folder).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("systemd");
        await Assert.That(refusal.Message).DoesNotContain("certainly-not-a-key");
    }
}
