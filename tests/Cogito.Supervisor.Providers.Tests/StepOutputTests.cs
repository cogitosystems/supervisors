using System.Text;

namespace Cogito.Supervisor.Providers.Tests;

// A step's output and arguments (feature 0087 R8, R9, ADR-0095): redacted of the attempt's secrets and of passwords in
// addresses, before anything is cut; control characters but newline and tab removed; cut from the start to 64 KiB.
public sealed class StepOutputTests
{
    private const string Key = "eyJwbGF0Zm9ybSI6Imh0dHBzOi8vYXBpLmNvZ2l0bzIuYWkiLCJpZCI6IjEyMyJ9";

    [Test]
    public async Task KnownSecretsAndAddressPasswordsAreRedacted()
    {
        var (text, cut) = StepOutput.Prepare($"connecting with {Key}\nproxy https://bob:hunter2@proxy.example/ ok\n", [Key], cutAlready: false);

        await Assert.That(text).IsEqualTo("connecting with [redacted]\nproxy https://bob:[redacted]@proxy.example/ ok\n");
        await Assert.That(cut).IsFalse();
    }

    [Test]
    [Arguments("apt://u:p@x/", "apt://u:[redacted]@x/")]
    [Arguments("http://user:pa:ss@host", "http://user:[redacted]@host")]
    [Arguments("https://host/path?a=b@c", "https://host/path?a=b@c")]
    [Arguments("mailto:bob@example.com", "mailto:bob@example.com")]
    [Arguments("https://bob@example.com/", "https://bob@example.com/")]
    public async Task APasswordInAnyAddressIsRedactedAndNothingElse(string written, string expected)
    {
        await Assert.That(StepOutput.Redact(written, [])).IsEqualTo(expected);
    }

    // a secret straddling the cut: its last 64 KiB begin halfway through it, and still no part of it is left
    [Test]
    public async Task ASecretStraddlingTheCutIsStillRedacted()
    {
        var tail = new string('x', StepOutput.MaxBytes - (Key.Length / 2));
        var written = new string('a', 1000) + Key + tail;

        var (text, cut) = StepOutput.Prepare(written, [Key], cutAlready: false);

        await Assert.That(cut).IsTrue();
        await Assert.That(text).DoesNotContain(Key[(Key.Length / 2)..]);
        await Assert.That(text).DoesNotContain(Key[..8]);
        await Assert.That(text.EndsWith(tail, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task LongOutputIsCutFromItsStartAndControlCharactersRemoved()
    {
        var written = new StringBuilder();
        while (written.Length < 200 * 1024)
        {
            written.Append("line\twith \u001b[31mcolour\u001b[0m and \0 nul\r\n");
        }

        written.Append("last line");

        var (text, cut) = StepOutput.Prepare(written.ToString(), [], cutAlready: false);

        await Assert.That(Encoding.UTF8.GetByteCount(text)).IsLessThanOrEqualTo(StepOutput.MaxBytes);
        await Assert.That(text.EndsWith("last line", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text).DoesNotContain("\u001b");
        await Assert.That(text).DoesNotContain("\0");
        await Assert.That(text).DoesNotContain("\r");
        await Assert.That(text).Contains("\n");
        await Assert.That(text).Contains("\t");
        await Assert.That(cut).IsTrue();
    }

    // cut at a character's boundary: a character of several bytes is kept whole or left out
    [Test]
    public async Task TheCutKeepsWholeCharacters()
    {
        var written = new string('é', StepOutput.MaxBytes) + "🙂";

        var kept = StepOutput.Last(written, StepOutput.MaxBytes);

        await Assert.That(Encoding.UTF8.GetByteCount(kept)).IsLessThanOrEqualTo(StepOutput.MaxBytes);
        await Assert.That(kept.EndsWith("🙂", StringComparison.Ordinal)).IsTrue();
        await Assert.That(kept[0]).IsEqualTo('é');
    }

    [Test]
    public async Task OutputTheChannelCutIsCutThoughShort()
    {
        var (text, cut) = StepOutput.Prepare("the end\n", [], cutAlready: true);

        await Assert.That(text).IsEqualTo("the end\n");
        await Assert.That(cut).IsTrue();
    }

    [Test]
    public async Task SealedValuesAreLeftOutOfArguments()
    {
        var arguments = StepOutput.Arguments(["--bundle", "/b.tar.gz", "--key-sealed", "BASE64URL", "--store-key-sealed", "MORE", "--harness", "h"]);

        await Assert.That(arguments).IsEqualTo("--bundle /b.tar.gz --key-sealed [sealed] --store-key-sealed [sealed] --harness h");
    }

    [Test]
    public async Task AScriptsEnvironmentIsItsArguments()
    {
        await Assert.That(StepOutput.Environment(new Dictionary<string, string> { ["BUNDLE_ACTION"] = "fetch", ["BUNDLE_SHA256"] = "ab" }))
            .IsEqualTo("BUNDLE_ACTION=fetch BUNDLE_SHA256=ab");
    }
}
