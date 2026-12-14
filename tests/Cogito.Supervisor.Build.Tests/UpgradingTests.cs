using Build;

namespace Cogito.Supervisor.Build.Tests;

/// <summary>A template README's <em>Upgrading</em> section (feature 0072 R5, R6): what each version names, and what that excuses.</summary>
public sealed class UpgradingTests
{
    private const string Readme =
        """
        # A supervisor

        ## Deploying it

        ### 0.4.0

        `outside Upgrading` is not named.

        ## Upgrading

        An upgrade applies the tag's template; a change is listed under `### <version>`.

        ### 0.3.0

        - `google_compute_network.cogito`: delete the old network after upgrading.
        - `Service AWS::ECS::Service` and `Microsoft.KeyVault/vaults [variables('vaultName')]`.

        ### Not a version

        - `in no version`

        ### 0.2.9

        - `at the tag`

        ## Removing it

        `after Upgrading`
        """;

    [Test]
    public async Task EachVersionNamesWhatItsSectionHasInBackticks()
    {
        var upgrading = Upgrading.Read(Readme);

        await Assert.That(upgrading.Named.Keys).IsEquivalentTo([new Version(0, 3, 0), new Version(0, 2, 9)]);
        await Assert.That(upgrading.Named[new Version(0, 3, 0)]).IsEquivalentTo(
            ["google_compute_network.cogito", "Service AWS::ECS::Service", "Microsoft.KeyVault/vaults [variables('vaultName')]"]);
        await Assert.That(upgrading.Named[new Version(0, 2, 9)]).IsEquivalentTo(["at the tag"]);
    }

    [Test]
    public async Task OnlyAVersionAfterTheTagExcuses()
    {
        var upgrading = Upgrading.Read(Readme);

        await Assert.That(upgrading.Excuses("google_compute_network.cogito", "0.2.9")).IsTrue();
        await Assert.That(upgrading.Excuses("google_compute_network.cogito", "0.3.0")).IsFalse();
        await Assert.That(upgrading.Excuses("at the tag", "0.2.9")).IsFalse();
        await Assert.That(upgrading.Excuses("in no version", "0.2.9")).IsFalse();
        await Assert.That(upgrading.Excuses("outside Upgrading", "0.2.9")).IsFalse();
        await Assert.That(upgrading.Excuses("after Upgrading", "0.2.9")).IsFalse();
    }

    [Test]
    [Arguments("azure")]
    [Arguments("gcp")]
    [Arguments("aws")]
    public async Task EachTemplatesReadmeHasAnUpgradingSectionWithNoEntriesYet(string cloud)
    {
        var readme = await File.ReadAllTextAsync(Path.Join(Repository.Root(), "deploy", cloud, "README.md"));

        await Assert.That(readme).Contains("\n## Upgrading\n");
        await Assert.That(Upgrading.Read(readme).Named).IsEmpty();
    }
}
