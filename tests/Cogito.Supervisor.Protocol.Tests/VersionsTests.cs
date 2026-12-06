using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>
/// <c>protocol/versions.json</c> holds the two contracts' versions, and the prose agrees with it (feature 0027 FR6,
/// ADR-0042): a version moved in <c>README.md</c> or <c>launcher.md</c> alone fails here, naming the page and both.
/// </summary>
public sealed partial class VersionsTests
{
    private static readonly string Root = Path.Join(AppContext.BaseDirectory, "protocol");

    [Test]
    public async Task ItHoldsBothVersionsAsMajorMinor()
    {
        var versions = Versions();

        await Assert.That(versions.Keys).IsEquivalentTo(["protocol", "launcher"]);
        foreach (var (name, version) in versions)
        {
            await Assert.That(MajorMinor().IsMatch(version)).IsTrue().Because($"versions.json's {name} is MAJOR.MINOR, not '{version}'");
        }
    }

    [Test]
    [Arguments("protocol", "README.md", "This document is version")]
    [Arguments("launcher", "launcher.md", "It is version")]
    public async Task ThePageStatesTheVersionItHolds(string name, string page, string sentence)
    {
        var disagreement = Disagreement(page, File.ReadAllText(Path.Join(Root, page)), sentence, Versions()[name]);

        await Assert.That(disagreement).IsNull();
    }

    // Feature 0040, R10 (ADR-0062): the launcher contract the supervisor and local's launcher speak is the one it holds
    [Test]
    public async Task TheSupervisorSpeaksTheLauncherContractItHolds()
    {
        await Assert.That(Cogito.Supervisor.Providers.Setup.SetupActions.LauncherContract).IsEqualTo(Versions()["launcher"]);
        await Assert.That(Cogito.Supervisor.Bundles.LauncherContracts.Current).IsEqualTo(Versions()["launcher"]);
    }

    // Scenario: A version moved in the prose alone
    [Test]
    public async Task AVersionMovedInTheProseAloneFailsNamingThePageAndBoth()
    {
        var disagreement = Disagreement("launcher.md", "against a copy. It is version `2.2`, and changes by the same rules.", "It is version", "2.1");

        await Assert.That(disagreement).IsEqualTo("launcher.md states version 2.2, and versions.json says 2.1.");
    }

    [Test]
    public async Task APageThatStatesNoVersionIsNamed()
    {
        var disagreement = Disagreement("launcher.md", "It changes by the same rules.", "It is version", "2.1");

        await Assert.That(disagreement).IsEqualTo("launcher.md states no version as \"It is version `X`\", and versions.json says 2.1.");
    }

    /// <summary>
    /// How <paramref name="page"/>'s stated version, in <paramref name="sentence"/> followed by <c>`X`</c>, disagrees with
    /// <paramref name="expected"/>; <see langword="null"/> when it agrees.
    /// </summary>
    private static string? Disagreement(string page, string text, string sentence, string expected)
    {
        var match = Regex.Match(text, Regex.Escape(sentence) + @"\s+`([^`]+)`");
        if (!match.Success)
        {
            return $"{page} states no version as \"{sentence} `X`\", and versions.json says {expected}.";
        }

        var stated = match.Groups[1].Value;
        return stated == expected ? null : $"{page} states version {stated}, and versions.json says {expected}.";
    }

    private static Dictionary<string, string> Versions() =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Join(Root, "versions.json")))!;

    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex MajorMinor();
}
