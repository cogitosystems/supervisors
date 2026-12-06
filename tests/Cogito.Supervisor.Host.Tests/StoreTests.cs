using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// <c>Store</c> (feature 0009 R14, ADR-0035, feature 0010 R18, ADR-0055): unset, the store is <c>secrets.dat</c> as
/// before; a store the variant has (here <c>fakevault</c>) is opened through the registration, needs its address and no
/// key source; anything else exits 2 before the store opens, naming the stores it has. The vault stores themselves are
/// <c>Cogito.Supervisor.Secrets.Tests</c>'.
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

    // Scenario: A store the variant doesn't have is refused (feature 0010 R18)
    [Test]
    public async Task AStoreTheVariantDoesntHaveExitsWithTwoNamingTheFile()
    {
        var (exitCode, output) = this.Run("--store", "secretsmanager", "--key-source", "configuration");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("'secretsmanager' is not a store this supervisor has: --store takes file.");
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    [Test]
    public async Task AnUnknownStoreExitsWithTwoNamingTheStoresItHas()
    {
        var (exitCode, output) = this.RunWith(new FakeVaultKind(), "--store", "s3", "--key-source", "configuration");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("'s3' is not a store this supervisor has: --store takes file or fakevault.");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AVaultStoreWithoutStoreUriExitsWithTwoAndReadsNoKeySource(bool checking)
    {
        string[] args = ["--Store", "fakevault"];
        var (exitCode, output) = checking ? this.RunWith(new FakeVaultKind(), ["check", .. args]) : this.RunWith(new FakeVaultKind(), args);

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("The store fakevault needs --store-uri");
        await Assert.That(output).DoesNotContain("key source");
    }

    [Test]
    public async Task AStoreUriTheKindRefusesExitsWithTwo()
    {
        var (exitCode, output) = this.RunWith(new FakeVaultKind(), "--store", "fakevault", "--store-uri", "http://vault.example/", "--store-name", "eu-1");

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.NoStoreKey);
        await Assert.That(output).Contains("--store-uri is not a fake vault's address");
    }

    // Scenario: A replaced task is the same supervisor (feature 0010 R18, R19): the store is the registration's, and the
    // saved connection in it is read with no data folder of its own
    [Test]
    public async Task AVaultStoreIsOpenedThroughTheRegistration()
    {
        var vault = new FakeVaultKind();
        vault.Secrets["eu-1-supervisor-platform-url"] = "http://127.0.0.1:9/";
        vault.Secrets["eu-1-supervisor-node-id"] = "node-in-the-vault";
        vault.Secrets["eu-1-supervisor-enrollment-token"] = "token";
        vault.Secrets["eu-2-supervisor-node-id"] = "another-node";

        var (_, output) = this.RunWith(vault, "check", "--store", "fakevault", "--store-uri", "https://vault.example/", "--store-name", "eu-1");

        await Assert.That(output).Contains("The preflight of supervisor node-in-the-vault");
        await Assert.That(vault.Opened).IsEquivalentTo([(new Uri("https://vault.example/"), "eu-1")]);
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    // Feature 0024, ADR-0038: a store that is a Key Vault has no key, so no source, and is protected by the vault; a
    // store opened with a key reports the source it was named and what that source says
    [Test]
    public async Task AVaultStoreReportsVaultAndNoSource()
    {
        var host = SupervisorProgram.Reported(Configuration(("Store", "fakevault")), null);

        await Assert.That(host.KeySource).IsNull();
        await Assert.That(host.KeyProtection).IsEqualTo(KeyProtection.Vault);
        await Assert.That(host.Os).IsEqualTo(HostReport.Current.Os);
    }

    [Test]
    [Arguments("systemd", "disk", "disk")]
    [Arguments("systemd", null, null)]
    [Arguments(" Configuration ", "hardware", "configuration")]
    public async Task AStoreOpenedWithAKeyReportsItsSourceAndWhatItSays(string named, string? given, string? protection)
    {
        var configuration = Configuration(("KeySource", named), ("KeyProtection", given), ("CREDENTIALS_DIRECTORY", this.folder), ("StoreKey", "unread"));
        var source = StoreKeyOptions.Resolve(
            configuration,
            new HostingEnvironment { EnvironmentName = "Production" },
            NullLogger.Instance,
            _ => null);

        var host = SupervisorProgram.Reported(configuration, source);

        await Assert.That(host.KeySource).IsEqualTo(named.Trim().ToLowerInvariant());
        await Assert.That(host.KeyProtection).IsEqualTo(protection);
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

    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();

    /// <summary>Runs the supervisor, or <c>check</c> when it is the first argument, as Production on this test's data folder.</summary>
    private (int ExitCode, string Output) Run(params string[] args) => this.RunWith(null, args);

    /// <summary>As <see cref="Run"/>, with a variant that has the store <paramref name="vault"/>.</summary>
    private (int ExitCode, string Output) RunWith(FakeVaultKind? vault, params string[] args)
    {
        var output = new StringWriter();
        string[] verb = args is ["check", ..] ? ["check"] : [];
        var exitCode = FakeRegistration.Run([.. verb, "--environment", "Production", "--data", this.Data, .. args[verb.Length..]], output, vault is null ? null : [vault]);
        return (exitCode, output.ToString());
    }
}
