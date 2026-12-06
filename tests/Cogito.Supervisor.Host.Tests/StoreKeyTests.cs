using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// The supervisor's store key comes from the key source named at start (R1, R6, R7; ADR-0263): with none named, no key,
/// or a key that does not open its store, it exits with 2 and says why, and never says the key. The sources themselves
/// are <c>Cogito.Supervisor.Secrets.Tests</c>'.
/// </summary>
public sealed class StoreKeyTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-" + Guid.NewGuid().ToString("N"));

    public StoreKeyTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private string Data => Path.Combine(this.folder, "data");

    [Test]
    public async Task ASupervisorWithNoKeySourceExitsWithTwoListingTheFour()
    {
        var (exitCode, output) = this.Run();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("--key-source");
        await Assert.That(output).Contains("systemd, dpapi, configuration, cogito2");
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    [Test]
    public async Task AnUnknownKeySourceExitsWithTwoListingTheFour()
    {
        var (exitCode, output) = this.Run("--key-source", "tpm");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("'tpm' is not a key source");
        await Assert.That(output).Contains("systemd, dpapi, configuration, cogito2");
    }

    [Test]
    public async Task WithNoCredentialTheSystemdSourceExitsWithTwoSayingTheUnitMustLoadIt()
    {
        var (exitCode, output) = this.Run("--key-source", "systemd", "--CREDENTIALS_DIRECTORY", string.Empty);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("must load the credential 'store-key'");
    }

    [Test]
    public async Task AKeyThatDoesNotOpenTheStoreExitsWithTwoNamingTheSourceAndNotTheKey()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath(), Key(0x2C)))
        {
            store.Set("supervisor-private-key", "anything");
        }

        var wrong = Convert.ToBase64String(Key(0x11));
        var (exitCode, output) = this.Run("--key-source", "systemd", "--CREDENTIALS_DIRECTORY", this.Credentials(wrong));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("systemd");
        await Assert.That(output).Contains("does not open the secret store");
        await Assert.That(output).DoesNotContain(wrong);
        await Assert.That(this.Logs()).Contains("exit code 2");
        await Assert.That(this.Logs()).DoesNotContain(wrong);
    }

    [Test]
    public async Task SomethingThatIsNotAKeyExitsWithTwoWithoutRepeatingIt()
    {
        var (exitCode, output) = this.Run("--key-source", "configuration", "--StoreKey", "certainly-not-one");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("configuration");
        await Assert.That(output).DoesNotContain("certainly-not-one");
    }

    [Test]
    public async Task EncryptionKeyAloneIsNotTheKey()
    {
        var old = Convert.ToBase64String(Key(0x2C));

        var (exitCode, output) = this.Run("--key-source", "configuration", "--EncryptionKey", old);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("EncryptionKey is set but no longer read");
        await Assert.That(output).DoesNotContain(old);
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    [Test]
    public async Task WithEncryptionKeySetItWarnsAndOpensTheStoreWithStoreKey()
    {
        var key = Key(0x2C);
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath(), key))
        {
            store.Set("anything", "kept");
        }

        // Past the store, the supervisor wants a connection key, and this is not one: it gets that far only with the
        // store open, which EncryptionKey's value would not have opened.
        InvalidOperationException? refused = null;
        try
        {
            this.Run(
                "--key-source", "configuration",
                "--StoreKey", Convert.ToBase64String(key),
                "--EncryptionKey", Convert.ToBase64String(Key(0x11)),
                "--key", "not-a-connection-key");
        }
        catch (InvalidOperationException ex)
        {
            refused = ex;
        }

        await Assert.That(refused?.Message).IsEqualTo("That is not a connection key: copy it again from the web app.");
        await Assert.That(this.Logs()).Contains("The setting EncryptionKey is no longer read");
        await Assert.That(this.Logs()).Contains("The secret store's key comes from the key source configuration");
    }

    // Scenario: The key source keyvault is gone (feature 0010 R20, ADR-0055)
    [Test]
    public async Task TheKeySourceKeyVaultExitsWithTwoSayingItIsNoLongerSupported()
    {
        var (exitCode, output) = this.Run("--key-source", "keyvault", "--key-source-uri", "https://cogito-test.vault.azure.net/secrets/store-key");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("The key source keyvault is no longer supported (ADR-0055). Reinstall with --key-source cogito2 or systemd and a new connection key.");
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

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

    private static byte[] Key(byte fill)
    {
        var key = new byte[32];
        Array.Fill(key, fill);
        return key;
    }

    /// <summary>Runs the supervisor as Production (no user secrets, no Development settings) on this test's data folder.</summary>
    private (int ExitCode, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        var exitCode = FakeRegistration.Run(["--environment", "Production", "--data", this.Data, .. args], output);
        return (exitCode, output.ToString());
    }

    private string StorePath()
    {
        Directory.CreateDirectory(this.Data);
        return Path.Combine(this.Data, "secrets.dat");
    }

    /// <summary>Everything the supervisor logged, once it has stopped and let go of its log.</summary>
    private string Logs()
    {
        var logs = Path.Combine(this.Data, "logs");
        return Directory.Exists(logs) ? string.Concat(Directory.GetFiles(logs).Select(File.ReadAllText)) : string.Empty;
    }

    /// <summary>A credentials directory, as systemd makes one, holding <c>store-key</c>.</summary>
    private string Credentials(string storeKey)
    {
        var credentials = Path.Combine(this.folder, "credentials-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(credentials);
        File.WriteAllText(Path.Combine(credentials, "store-key"), storeKey);
        return credentials;
    }
}
