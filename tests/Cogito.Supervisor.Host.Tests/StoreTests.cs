using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// <c>Store</c> (feature 0009 R14, ADR-0035): unset, the store is <c>secrets.dat</c> as before; <c>keyvault</c> needs a
/// vault's address and no key source; anything else exits 2 before the store opens. The vault store itself is
/// <c>Cogito.Supervisor.Secrets.Tests</c>' (<c>KeyVaultSecretsStoreTests</c>).
/// </summary>
public sealed class StoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-store-" + Guid.NewGuid().ToString("N"));

    public StoreTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private string Data => Path.Combine(this.folder, "data");

    [Test]
    public async Task WithStoreUnsetItOpensSecretsDatAsBefore()
    {
        var key = Enumerable.Repeat((byte)0x2C, 32).ToArray();
        Directory.CreateDirectory(this.Data);
        using (var store = EncryptedFileSecretsStore.Open(Path.Combine(this.Data, "secrets.dat"), key))
        {
            // a platform nobody answers at: check's platform check fails, which is not what this test is about
            store.Set("supervisor-platform-url", "http://127.0.0.1:9/");
            store.Set("supervisor-node-id", "node-in-the-file");
            store.Set("supervisor-enrollment-token", "token");
        }

        var (_, output) = this.Run("check", "--key-source", "configuration", "--StoreKey", Convert.ToBase64String(key));

        await Assert.That(output).Contains("The preflight of supervisor node-in-the-file");
    }

    [Test]
    public async Task AnUnknownStoreExitsWithTwoNamingBoth()
    {
        var (exitCode, output) = this.Run("--store", "s3", "--key-source", "configuration");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("'s3' is not a store. --store takes file or keyvault.");
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task KeyVaultWithoutStoreUriExitsWithTwoAndReadsNoKeySource(bool checking)
    {
        string[] args = ["--Store", "keyvault"];
        var (exitCode, output) = checking ? this.Run(["check", .. args]) : this.Run(args);

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("needs --store-uri");
        await Assert.That(output).DoesNotContain("key source");
    }

    [Test]
    public async Task AStoreUriThatIsNotAVaultsAddressExitsWithTwo()
    {
        var (exitCode, output) = this.Run("--store", "keyvault", "--store-uri", "http://cogito-test.vault.azure.net/");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("--store-uri is not a Key Vault's address");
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

    /// <summary>Runs the supervisor, or <c>check</c> when it is the first argument, as Production on this test's data folder.</summary>
    private (int ExitCode, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        string[] verb = args is ["check", ..] ? ["check"] : [];
        var exitCode = FakeRegistration.Run([.. verb, "--environment", "Production", "--data", this.Data, .. args[verb.Length..]], output);
        return (exitCode, output.ToString());
    }
}
