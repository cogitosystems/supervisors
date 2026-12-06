namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>Feature 0040, R1: <c>--bundle &lt;path&gt;</c> taken out, every other argument passed through as given.</summary>
public sealed class ArgumentsTests
{
    [Test]
    public async Task TheBundleIsTakenOutAndTheRestPassThroughInOrder()
    {
        var arguments = Arguments.Split(["install", "--bundle", "/b.tar.gz", "--key", "-", "--harness", "h"]);

        await Assert.That(arguments.Target).IsEqualTo("install");
        await Assert.That(arguments.Bundle).IsEqualTo("/b.tar.gz");
        await Assert.That(arguments.Rest).IsEquivalentTo(["--key", "-", "--harness", "h"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task WithoutABundleEverythingButTheTargetPassesThrough()
    {
        var arguments = Arguments.Split(["machine-configure", "--maintenance", "security"]);

        await Assert.That(arguments.Bundle).IsNull();
        await Assert.That(arguments.Rest).IsEquivalentTo(["--maintenance", "security"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("")]
    [Arguments("--harness h")]
    public async Task WithoutATargetThereIsNone(string args)
    {
        await Assert.That(Arguments.Split(args.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Target).IsNull();
    }

    [Test]
    [Arguments(new[] { "install", "--bundle" }, "needs the path")]
    [Arguments(new[] { "install", "--bundle", "/a", "--bundle", "/b" }, "given twice")]
    [Arguments(new[] { "install", "--bundle=/a" }, "as the next argument")]
    public async Task ABundleGivenOtherwiseIsRefused(string[] args, string reason)
    {
        var refusal = Assert.Throws<LauncherException>(() => Arguments.Split(args));

        await Assert.That(refusal.Code).IsEqualTo(2);
        await Assert.That(refusal.Message).Contains(reason);
    }
}
