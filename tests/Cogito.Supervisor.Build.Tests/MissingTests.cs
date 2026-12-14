using Build;

namespace Cogito.Supervisor.Build.Tests;

/// <summary>
/// What an upgrade from a release would lose (feature 0072 R6): the release's identities that <c>HEAD</c>'s lack,
/// less those a <c>moved</c> block carries and those <em>Upgrading</em> names in a later version.
/// </summary>
public sealed class MissingTests
{
    private const string Tag = "0.2.9";

    private static readonly Upgrading None = Upgrading.Read(string.Empty);

    [Test]
    public async Task EveryResourceKeptIsNothingMissing()
    {
        var before = Resources.Of(["google_compute_network.cogito", "google_compute_router.cogito"]);

        await Assert.That(Templates.Missing(before, before, None, Tag)).IsEmpty();
    }

    [Test]
    public async Task ANewResourceIsNothingMissing()
    {
        var before = Resources.Of(["google_compute_network.cogito"]);
        var now = Resources.Of(["google_compute_network.cogito", "google_compute_router.cogito"]);

        await Assert.That(Templates.Missing(before, now, None, Tag)).IsEmpty();
    }

    [Test]
    public async Task ARenameWithoutAMovedBlockIsMissing()
    {
        var before = TerraformResources.Read(["""resource "google_compute_network" "cogito" {}"""]);
        var now = TerraformResources.Read(["""resource "google_compute_network" "vpc" {}"""]);

        await Assert.That(Templates.Missing(before, now, None, Tag)).IsEquivalentTo(["google_compute_network.cogito"]);
    }

    [Test]
    public async Task ARenameWithAMovedBlockIsKept()
    {
        var before = TerraformResources.Read(["""resource "google_compute_network" "cogito" {}"""]);
        var now = TerraformResources.Read(
        [
            """
            resource "google_compute_network" "vpc" {}

            moved {
              from = google_compute_network.cogito
              to   = google_compute_network.vpc
            }
            """,
        ]);

        await Assert.That(Templates.Missing(before, now, None, Tag)).IsEmpty();
    }

    [Test]
    public async Task AMovedBlockToAResourceNotThereIsStillMissing()
    {
        var before = TerraformResources.Read(["""resource "google_compute_network" "cogito" {}"""]);
        var now = TerraformResources.Read(["moved {\n  from = google_compute_network.cogito\n  to = google_compute_network.vpc\n}"]);

        await Assert.That(Templates.Missing(before, now, None, Tag)).IsEquivalentTo(["google_compute_network.cogito"]);
    }

    [Test]
    public async Task AChangedTypeIsMissing()
    {
        var before = CloudFormationResources.Read("Resources:\n  Service:\n    Type: AWS::ECS::Service\n");
        var now = CloudFormationResources.Read("Resources:\n  Service:\n    Type: AWS::ECS::TaskSet\n");

        await Assert.That(Templates.Missing(before, now, None, Tag)).IsEquivalentTo(["Service AWS::ECS::Service"]);
    }

    [Test]
    public async Task ARenamedVaultIsMissingUnlessALaterVersionNamesIt()
    {
        var folder = Directory.CreateTempSubdirectory("cogito-templates-test-");
        try
        {
            var azure = Path.Join(Repository.Root(), "deploy", "azure");
            foreach (var file in Directory.EnumerateFiles(azure))
            {
                File.Copy(file, Path.Join(folder.FullName, Path.GetFileName(file)));
            }

            var main = Path.Join(folder.FullName, "main.bicep");
            await File.WriteAllTextAsync(main, (await File.ReadAllTextAsync(main)).ReplaceLineEndings("\n").Replace("= if (makesVault) {\n  name: vaultName", "= if (makesVault) {\n  name: '${vaultName}-store'", StringComparison.Ordinal));

            var before = ArmResources.Read(await global::Build.Bicep.BuildAsync(Path.Join(azure, "main.bicep")));
            var now = ArmResources.Read(await global::Build.Bicep.BuildAsync(main));

            const string Vault = "Microsoft.KeyVault/vaults [variables('vaultName')]";
            await Assert.That(Templates.Missing(before, now, None, Tag)).Contains(Vault);

            var atTheTag = Upgrading.Read($"## Upgrading\n\n### 0.2.9\n\n- `{Vault}`: move its secrets.\n");
            await Assert.That(Templates.Missing(before, now, atTheTag, Tag)).Contains(Vault);

            var later = Upgrading.Read($"## Upgrading\n\n### 0.3.0\n\n- `{Vault}`: move its secrets.\n");
            await Assert.That(Templates.Missing(before, now, later, Tag)).DoesNotContain(Vault);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
