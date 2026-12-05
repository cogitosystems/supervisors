using Cogito.Supervisor.Providers.Setup;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>The key source a supervisor names to install (launcher contract 2.4, feature 0031 R9): keyvault or secretsmanager, and an https secret.</summary>
public sealed class KeySourceTests
{
    [Test]
    public async Task ItsArgumentsNameTheSourceAndTheSecret()
    {
        var source = new KeySource(KeySource.KeyVault, new Uri("https://cogito-vault.vault.azure.net/secrets/harness-14c7ad234fe94175a9b0d0e6bbde2973"));

        await Assert.That(source.Arguments).IsEquivalentTo(
            ["--key-source", "keyvault", "--key-source-uri", "https://cogito-vault.vault.azure.net/secrets/harness-14c7ad234fe94175a9b0d0e6bbde2973"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("systemd")]
    [Arguments("cogito2")]
    [Arguments("")]
    public async Task ASourceASupervisorDoesNotNameIsRefused(string kind)
    {
        var refused = Assert.Throws<ArgumentException>(() => new KeySource(kind, new Uri("https://cogito-vault.vault.azure.net/secrets/harness-1")));

        await Assert.That(refused.Message).Contains("keyvault or secretsmanager");
    }

    [Test]
    [Arguments("http://cogito-vault.vault.azure.net/secrets/harness-1")]
    [Arguments("secrets/harness-1")]
    public async Task ASecretThatIsNotAnHttpsAddressIsRefused(string secret)
    {
        var refused = Assert.Throws<ArgumentException>(() => new KeySource(KeySource.KeyVault, new Uri(secret, UriKind.RelativeOrAbsolute)));

        await Assert.That(refused.Message).Contains("https address");
    }
}
