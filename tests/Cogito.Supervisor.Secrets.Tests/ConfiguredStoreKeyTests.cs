namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>The source <c>configuration</c>: the value <c>StoreKey</c>, warned about outside Development (R5).</summary>
public sealed class ConfiguredStoreKeyTests : DataFolderTest
{
    [Test]
    public async Task InDevelopmentTheValueIsTheKeyAndNothingIsWarned()
    {
        var key = Key(0x42);
        var logger = new ListLogger();

        var read = new ConfiguredStoreKey(Convert.ToBase64String(key), isDevelopment: true, logger).Read(this.Folder);

        await Assert.That(read.SequenceEqual(key)).IsTrue();
        await Assert.That(logger.Warnings).IsEmpty();
    }

    [Test]
    public async Task OutsideDevelopmentItWarnsThatTheKeyIsOnlyAsSafeAsItsConfiguration()
    {
        var text = Convert.ToBase64String(Key(0x42));
        var logger = new ListLogger();

        new ConfiguredStoreKey(text, isDevelopment: false, logger).Read(this.Folder);

        await Assert.That(logger.Warnings.Count()).IsEqualTo(1);
        await Assert.That(logger.Warnings.Single()).Contains("only as safe as");
        await Assert.That(logger.Warnings.Single()).DoesNotContain(text);
    }

    [Test]
    [Arguments(null)]
    [Arguments("  ")]
    public async Task WithNoValueItIsRefusedNamingStoreKey(string? value)
    {
        var refusal = Refusal(() => new ConfiguredStoreKey(value, isDevelopment: true, new ListLogger()).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("StoreKey");
    }

    [Test]
    public async Task AValueThatIsNotAKeyIsRefusedNamingTheSourceAndNotTheValue()
    {
        var refusal = Refusal(() => new ConfiguredStoreKey("certainly-not-a-key", isDevelopment: true, new ListLogger()).Read(this.Folder));

        await Assert.That(refusal.Message).Contains("configuration");
        await Assert.That(refusal.Message).DoesNotContain("certainly-not-a-key");
    }
}
