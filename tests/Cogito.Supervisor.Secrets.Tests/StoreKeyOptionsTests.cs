using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TUnit.Core.Enums;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>The key source is named, and required; the retired settings are warned about and never read (R1, R7).</summary>
public sealed class StoreKeyOptionsTests : DataFolderTest
{
    private readonly ListLogger logger = new();

    [Test]
    [Arguments(null)]
    [Arguments(" ")]
    public async Task WithNoSourceNamedItListsTheFive(string? named)
    {
        var refusal = Refusal(() => this.Resolve(Configuration(("KeySource", named))));

        await Assert.That(refusal.Message).Contains("--key-source");
        await Assert.That(refusal.Message).Contains("systemd, dpapi, keyvault, configuration, cogito2");
    }

    [Test]
    [Arguments("tpm")]
    [Arguments("1")]
    [Arguments("systemd,dpapi")]
    public async Task AnUnknownSourceListsTheFive(string named)
    {
        var refusal = Refusal(() => this.Resolve(Configuration(("KeySource", named))));

        await Assert.That(refusal.Message).Contains("systemd, dpapi, keyvault, configuration, cogito2");
    }

    [Test]
    public async Task SystemdReadsTheCredentialsDirectoryFromTheEnvironment()
    {
        var key = Key(0x61);
        File.WriteAllText(Path.Combine(this.Folder, "store-key"), Convert.ToBase64String(key));

        var source = this.Resolve(Configuration(("KeySource", "systemd"), ("CREDENTIALS_DIRECTORY", this.Folder)));

        await Assert.That(source).IsTypeOf<SystemdCredentialStoreKey>();
        await Assert.That(source.Read(this.Folder).SequenceEqual(key)).IsTrue();
    }

    [Test]
    public async Task SystemdWithNoCredentialsDirectorySaysTheUnitMustLoadTheCredential()
    {
        var source = this.Resolve(Configuration(("KeySource", "systemd")));

        var refusal = Refusal(() => source.Read(this.Folder));

        await Assert.That(refusal.Message).Contains("must load the credential 'store-key'");
    }

    [Test]
    public async Task ConfigurationReadsStoreKey()
    {
        var key = Key(0x62);

        var source = this.Resolve(Configuration(("KeySource", "Configuration"), ("StoreKey", Convert.ToBase64String(key))));

        await Assert.That(source).IsTypeOf<ConfiguredStoreKey>();
        await Assert.That(source.Read(this.Folder).SequenceEqual(key)).IsTrue();
    }

    [Test]
    public async Task ConfigurationWarnsOutsideDevelopmentAlone()
    {
        var configuration = Configuration(("KeySource", "configuration"), ("StoreKey", Convert.ToBase64String(Key(0x62))));

        this.Resolve(configuration, environment: "Development").Read(this.Folder);
        await Assert.That(this.logger.Warnings).IsEmpty();

        this.Resolve(configuration, environment: "Production").Read(this.Folder);
        await Assert.That(this.logger.Warnings.Count()).IsEqualTo(1);
    }

    [Test]
    public async Task DpapiAnywhereButWindowsSaysItIsWindowsOnly()
    {
        var refusal = Refusal(() => this.Resolve(Configuration(("KeySource", "dpapi")), isWindows: false));

        await Assert.That(refusal.Message).Contains("dpapi is Windows only");
    }

    [Test]
    [RunOn(OS.Windows)]
    public async Task DpapiOnWindowsIsTheDpapiSource()
    {
        var source = this.Resolve(Configuration(("KeySource", "dpapi")), isWindows: true);

        await Assert.That(source.Description).StartsWith("dpapi");
    }

    [Test]
    public async Task KeyVaultIsTheHostsToAdd()
    {
        var added = new FixedStoreKey(Key(0x63));

        var source = this.Resolve(Configuration(("KeySource", "keyvault")), extra: named => named == StoreKeySource.KeyVault ? added : null);

        await Assert.That(source).IsSameReferenceAs(added);
    }

    [Test]
    public async Task KeyVaultInAProgramBuiltWithoutItIsRefused()
    {
        var refusal = Refusal(() => this.Resolve(Configuration(("KeySource", "keyvault"))));

        await Assert.That(refusal.Message).Contains("keyvault");
    }

    [Test]
    [Arguments("EncryptionKey")]
    [Arguments("Gateway:StoreKey")]
    public async Task ARetiredSettingIsWarnedAboutAndNotRead(string retired)
    {
        var key = Key(0x64);
        var old = Convert.ToBase64String(Key(0x65));

        var source = this.Resolve(
            Configuration(("KeySource", "configuration"), ("StoreKey", Convert.ToBase64String(key)), (retired, old)),
            environment: "Development");

        await Assert.That(source.Read(this.Folder).SequenceEqual(key)).IsTrue();
        await Assert.That(this.logger.Warnings.Count()).IsEqualTo(1);
        await Assert.That(this.logger.Warnings.Single()).Contains(retired);
        await Assert.That(this.logger.Warnings.Single()).Contains("StoreKey");
        await Assert.That(this.logger.Warnings.Single()).Contains("--key-source");
        await Assert.That(this.logger.Warnings.Single()).DoesNotContain(old);
    }

    [Test]
    public async Task ARetiredSettingAloneIsNotTheKey()
    {
        var old = Convert.ToBase64String(Key(0x65));

        var refusal = Refusal(() => this.Resolve(Configuration(("KeySource", "configuration"), ("EncryptionKey", old))));

        await Assert.That(refusal.Message).Contains("EncryptionKey is set but no longer read");
        await Assert.That(refusal.Message).DoesNotContain(old);
    }

    [Test]
    public async Task TheSourceIsLoggedOnceAndNeverTheKey()
    {
        var text = Convert.ToBase64String(Key(0x66));

        this.Resolve(Configuration(("KeySource", "configuration"), ("StoreKey", text)), environment: "Development");

        var lines = this.logger.Entries.Where(entry => entry.Level == LogLevel.Information).ToList();
        await Assert.That(lines.Count).IsEqualTo(1);
        await Assert.That(lines[0].Message).Contains("configuration");
        await Assert.That(lines[0].Message).DoesNotContain(text);
    }

    private IStoreKeySource Resolve(
        IConfiguration configuration,
        string environment = "Production",
        Func<StoreKeySource, IStoreKeySource?>? extra = null,
        bool? isWindows = null) =>
        StoreKeyOptions.Resolve(configuration, new TestEnvironment(environment), this.logger, extra ?? (_ => null), isWindows ?? OperatingSystem.IsWindows());
}
