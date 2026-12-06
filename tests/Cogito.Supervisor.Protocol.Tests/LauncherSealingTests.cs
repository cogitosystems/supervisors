using System.Text.RegularExpressions;
using Cogito.Supervisor.Providers.Setup;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>
/// The launcher contract <c>2.4</c> as ADR-0056 rewrote it (feature 0010 R21): <c>launcher.md</c> documents
/// <c>install-key</c>, <c>--key-sealed</c> and <c>--store-key-sealed</c> and no <c>--key-source</c>; its suite is
/// <c>sealing.md</c>'s, RFC 9180's identifiers; its <c>info</c> strings are what the supervisor seals under; and its sample
/// is a point the supervisor seals to.
/// </summary>
public sealed partial class LauncherSealingTests
{
    private static readonly string Launcher = File.ReadAllText(Path.Join(AppContext.BaseDirectory, "protocol", "launcher.md"));

    private static readonly string Sealing = File.ReadAllText(Path.Join(AppContext.BaseDirectory, "protocol", "sealing.md"));

    [Test]
    public async Task LauncherDocumentsInstallKeyAndTheSealedOptionsAndNoKeySource()
    {
        await Assert.That(Launcher).Contains("## `install-key`");
        await Assert.That(Launcher).Contains("`--key-sealed <value>`");
        await Assert.That(Launcher).Contains("`--store-key-sealed <value>`");
        var install = Launcher.Split('\n').Single(line => line.StartsWith("| `install` |", StringComparison.Ordinal));
        await Assert.That(install).DoesNotContain("--key-source");
        await Assert.That(Launcher).DoesNotContain("--key-source-uri");
        await Assert.That(SetupActions.SealingContract).IsEqualTo("2.4");
    }

    // RFC 9180 §7: DHKEM(P-256, HKDF-SHA256) 0x0010, HKDF-SHA256 0x0001, AES-256-GCM 0x0002
    [Test]
    [Arguments("DHKEM(P-256, HKDF-SHA256)", "0x0010")]
    [Arguments("HKDF-SHA256", "0x0001")]
    [Arguments("AES-256-GCM", "0x0002")]
    public async Task TheSuiteIsSealingsWithRfc9180sIdentifiers(string name, string id)
    {
        await Assert.That(Launcher).Contains($"{name}, `{id}`");
        await Assert.That(Sealing).Contains($"| {name} | `{id}` |");
    }

    [Test]
    public async Task TheInfoStringsAreTheOnesTheSupervisorSealsUnder()
    {
        await Assert.That(Launcher).Contains($"`{InstallKey.ConnectionInfo("<id>")}` for `--key-sealed`");
        await Assert.That(Launcher).Contains($"`{InstallKey.StoreInfo("<id>")}` for `--store-key-sealed`");
    }

    [Test]
    public async Task TheSampleAndTheExampleArePointsTheSupervisorSealsTo()
    {
        await Assert.That(InstallKey.Parse([Protocol.Sample("install-key")])).IsNotNull();
        await Assert.That(InstallKey.Parse([Example().Match(Launcher).Value])).IsNotNull();
    }

    [GeneratedRegex("""\{"public_key":"[A-Za-z0-9_-]+"\}""")]
    private static partial Regex Example();
}
