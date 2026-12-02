namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// The copied store opens what the package wrote (feature 0001, R3; ADR-0004): <c>Fixtures/secrets.dat</c> was written
/// by the package the store was copied from, at the commit its headers name (0.10.0), with a supervisor's four entries,
/// under the test key in <c>Fixtures/secrets.key</c>, which guards nothing else.
/// </summary>
public sealed class StoreFixtureTests : DataFolderTest
{
    private static readonly Dictionary<string, string> Written = new(StringComparer.Ordinal)
    {
        ["supervisor-private-key"] = "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgovviebOr/V5H0KFwf8pwtxCf9+lPl1FNJH+5pYl8s+yhRANCAAQXi1++9/e0vptRyetASUd9K7KctsYoR8ECxinNG3uhnrK0ZfRB4q7uuPhZcrItC3OXaXLTwK6aSGoJUL5lNNBd",
        ["supervisor-platform-url"] = "https://platform.example.test/",
        ["supervisor-node-id"] = "3e5de838-0efa-41bc-baa2-a7f75ad2afb0",
        ["supervisor-enrollment-token"] = "ISCkkViUfPKexyefToAvUpPrvYYiJrUmpcjV4krTNzc=",
    };

    public StoreFixtureTests()
    {
        File.Copy(Path.Join(AppContext.BaseDirectory, "Fixtures", "secrets.dat"), this.StorePath);
    }

    private static byte[] FixtureKey =>
        Convert.FromHexString(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Fixtures", "secrets.key")).Trim());

    [Test]
    public async Task AStoreThePackageWroteOpensAndReadsBackAllFourEntries()
    {
        using var store = EncryptedFileSecretsStore.Open(this.StorePath, FixtureKey);

        await Assert.That(store.Names).IsEquivalentTo(Written.Keys);
        foreach (var (name, value) in Written)
        {
            await Assert.That(store.Get(name)).IsEqualTo(value);
        }
    }

    [Test]
    public async Task AStoreThePackageWroteIsWrittenReopenedAndRead()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, FixtureKey))
        {
            store.Set("supervisor-node-id", "a-new-node");
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.StorePath, FixtureKey);

        await Assert.That(reopened.Get("supervisor-node-id")).IsEqualTo("a-new-node");
        await Assert.That(reopened.Get("supervisor-private-key")).IsEqualTo(Written["supervisor-private-key"]);
        await Assert.That(reopened.Get("supervisor-platform-url")).IsEqualTo(Written["supervisor-platform-url"]);
        await Assert.That(reopened.Get("supervisor-enrollment-token")).IsEqualTo(Written["supervisor-enrollment-token"]);
    }

    [Test]
    public async Task TheWrongKeyIsRefusedAndTheMessageHoldsNoSecret()
    {
        var wrong = Key(0x5A);

        var refusal = await Assert.That(() => EncryptedFileSecretsStore.Open(this.StorePath, wrong)).Throws<SecretsStoreException>();

        foreach (var secret in Written.Values.Append(Convert.ToHexString(FixtureKey)).Append(Convert.ToHexString(wrong)))
        {
            await Assert.That(refusal!.Message.Contains(secret, StringComparison.OrdinalIgnoreCase)).IsFalse();
        }
    }

    [Test]
    public async Task ASecondOpenFailsFastSayingTheStoreIsAlreadyOpen()
    {
        using var store = EncryptedFileSecretsStore.Open(this.StorePath, FixtureKey);

        var refusal = await Assert.That(() => EncryptedFileSecretsStore.Open(this.StorePath, FixtureKey)).Throws<SecretsStoreException>();

        await Assert.That(refusal!.Message).Contains("already open");
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo(Written["supervisor-node-id"]);
    }
}
