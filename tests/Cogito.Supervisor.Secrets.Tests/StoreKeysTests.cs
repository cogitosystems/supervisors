namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>A store key is the base64 of 32 bytes, and a refusal never repeats what it was given (R6).</summary>
public sealed class StoreKeysTests : DataFolderTest
{
    [Test]
    public async Task ANewKeyIsThirtyTwoBytesAndNotTheLastOne()
    {
        var first = StoreKeys.New();
        var second = StoreKeys.New();

        await Assert.That(first.Length).IsEqualTo(32);
        await Assert.That(first.SequenceEqual(second)).IsFalse();
    }

    [Test]
    public async Task TheBase64OfThirtyTwoBytesIsAKeyWhateverSurroundsIt()
    {
        var key = Key(0x5A);

        var parsed = StoreKeys.Parse("  " + Convert.ToBase64String(key) + "\r\n");

        await Assert.That(parsed.SequenceEqual(key)).IsTrue();
    }

    [Test]
    [Arguments("")]
    [Arguments("certainly not one")]
    [Arguments("c2hvcnQ=")]
    public async Task AnythingElseIsRefusedWithoutBeingRepeated(string text)
    {
        var refusal = Refusal(() => StoreKeys.Parse(text, "the source under test"));

        await Assert.That(refusal.Message).Contains("the source under test");
        await Assert.That(refusal.Message).Contains("base64 of 32 bytes");
        if (text.Length > 0)
        {
            await Assert.That(refusal.Message).DoesNotContain(text);
        }
    }

    [Test]
    public async Task AKeyThatIsTooLongIsRefused()
    {
        var text = Convert.ToBase64String(new byte[48]);

        var refusal = Refusal(() => StoreKeys.Parse(text));

        await Assert.That(refusal.Message).DoesNotContain(text);
    }
}
