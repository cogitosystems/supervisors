using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// A weak host's identity (ADR-0271, ADR-0045): the credential its unit decrypts into <c>$CREDENTIALS_DIRECTORY</c> is
/// read first, then <c>identity.json</c>; both hold what <see cref="IdentityFile.Serialize"/> answers.
/// </summary>
public sealed class IdentityFileTests : IDisposable
{
    private static readonly ConnectionKey Sealed = new(new Uri("https://api.cogito2.test/"), Guid.NewGuid().ToString("N"), "sealed-token");

    private static readonly ConnectionKey Plain = new(new Uri("https://api.cogito2.test/"), Guid.NewGuid().ToString("N"), "plain-token");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-identity-" + Guid.NewGuid().ToString("N"));

    public IdentityFileTests()
    {
        Directory.CreateDirectory(this.Data);
        Directory.CreateDirectory(this.Credentials);
    }

    private string Data => Path.Combine(this.folder, "data");

    private string Credentials => Path.Combine(this.folder, "credentials");

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    // Feature 0030, Scenario: The service reads its sealed identity
    [Test]
    public async Task TheCredentialIsReadBeforeIdentityJson()
    {
        using var sealedIdentity = IdentityKey.Create();
        using var plainIdentity = IdentityKey.Create();
        File.WriteAllBytes(Path.Combine(this.Credentials, IdentityFile.CredentialName), IdentityFile.Serialize(Sealed, sealedIdentity));
        IdentityFile.Write(this.Data, Plain, plainIdentity);

        var read = IdentityFile.Read(this.Data, this.Credentials)!.Value;
        using var identity = read.Identity;

        await Assert.That(read.Source).IsEqualTo(IdentitySource.Credential);
        await Assert.That(read.Connection).IsEqualTo(Sealed);
        await Assert.That(identity.PublicKeySpki).IsEqualTo(sealedIdentity.PublicKeySpki);
    }

    // Feature 0030, Scenario: An installed weak host from before, and a supervisor run by hand
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WithNoCredentialIdentityJsonIsRead(bool credentialsDirectory)
    {
        using var plainIdentity = IdentityKey.Create();
        IdentityFile.Write(this.Data, Plain, plainIdentity);

        var read = IdentityFile.Read(this.Data, credentialsDirectory ? this.Credentials : null)!.Value;
        using var identity = read.Identity;

        await Assert.That(read.Source).IsEqualTo(IdentitySource.File);
        await Assert.That(read.Connection).IsEqualTo(Plain);
        await Assert.That(identity.PublicKeySpki).IsEqualTo(plainIdentity.PublicKeySpki);
    }

    [Test]
    public async Task WithNeitherThereIsNoIdentity()
    {
        await Assert.That(IdentityFile.Read(this.Data, this.Credentials)).IsNull();
    }

    // FR4: a credential that isn't an identity is refused as a damaged identity.json is, saying to reinstall
    [Test]
    [Arguments("not json")]
    [Arguments("{}")]
    [Arguments("""{"connection":"not-a-key","private_key":"AAAA"}""")]
    public async Task ACredentialThatIsNotAnIdentityIsRefused(string content)
    {
        File.WriteAllText(Path.Combine(this.Credentials, IdentityFile.CredentialName), content);
        using var plainIdentity = IdentityKey.Create();
        IdentityFile.Write(this.Data, Plain, plainIdentity);

        var refusal = Refusal(() => IdentityFile.Read(this.Data, this.Credentials));

        await Assert.That(refusal.Message).Contains("damaged");
        await Assert.That(refusal.Message).Contains("supervisor.sh uninstall");
        await Assert.That(refusal.Message).DoesNotContain(content);
    }

    [Test]
    public async Task WhatIsSerializedIsWhatIdentityJsonHolds()
    {
        using var identity = IdentityKey.Create();
        IdentityFile.Write(this.Data, Plain, identity);

        await Assert.That(File.ReadAllBytes(IdentityFile.PathIn(this.Data))).IsEquivalentTo(IdentityFile.Serialize(Plain, identity));
    }

    private static StoreKeyException Refusal(Action read)
    {
        try
        {
            read();
        }
        catch (StoreKeyException exception)
        {
            return exception;
        }

        throw new InvalidOperationException("Expected a StoreKeyException and none was thrown.");
    }
}
