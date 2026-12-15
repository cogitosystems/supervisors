using Build;

namespace Cogito.Supervisor.Build.Tests;

/// <summary>
/// Each template kind's resource identities (feature 0072 R6), over fixture texts in the templates' own style and over
/// the real templates.
/// </summary>
public sealed class ReaderTests
{
    private static readonly string Root = Repository.Root();

    [Test]
    public async Task TerraformReadsEachResourceBlockAndMovedBlock()
    {
        var resources = TerraformResources.Read(
        [
            """
            resource "google_compute_network" "vpc" {
              name = "cogito"
            }

            resource "google_project_service" "apis" {
              for_each = toset(local.apis)
              service  = each.value
            }
            """,
            """
            moved {
              from = google_compute_network.cogito
              to   = google_compute_network.vpc
            }

            # resource "google_compute_router" "commented" {}
            """,
        ]);

        await Assert.That(resources.Identities).IsEquivalentTo(["google_compute_network.vpc", "google_project_service.apis"]);
        await Assert.That(resources.Moved["google_compute_network.cogito"]).IsEqualTo("google_compute_network.vpc");
    }

    [Test]
    public async Task TheGcpTemplateHasItsNetworkAndWorkerPool()
    {
        var resources = TerraformResources.Read(Directory.EnumerateFiles(Path.Join(Root, "deploy", "gcp"), "*.tf").Select(File.ReadAllText));

        await Assert.That(resources.Identities).Contains("google_compute_network.cogito");
        await Assert.That(resources.Identities).Contains("google_cloud_run_v2_worker_pool.supervisor");
    }

    [Test]
    public async Task CloudFormationReadsTheResourcesSectionAlone()
    {
        var resources = CloudFormationResources.Read(
            """
            Parameters:
              Group:
                Type: String

            Resources:
              # the network
              Vpc:
                Type: AWS::EC2::VPC
                Properties:
                  CidrBlock: 10.0.0.0/16
                  Tags:
                    - Key: Type
                      Value: not a type

              Service:
                Type: "AWS::ECS::Service"
                DependsOn: Vpc

            Outputs:
              Cluster:
                Value: !Ref Cluster
            """);

        await Assert.That(resources.Identities).IsEquivalentTo(["Vpc AWS::EC2::VPC", "Service AWS::ECS::Service"]);
    }

    [Test]
    public async Task TheAwsTemplateHasItsService()
    {
        var resources = CloudFormationResources.Read(await File.ReadAllTextAsync(Path.Join(Root, "deploy", "aws", "supervisor.yaml")));

        await Assert.That(resources.Identities).Contains("Service AWS::ECS::Service");
        await Assert.That(resources.Identities).Contains("TaskRole AWS::IAM::Role");
    }

    [Test]
    public async Task ArmReadsAnArrayOfResourcesAndNestedDeployments()
    {
        var resources = ArmResources.Read(
            """
            {
              "resources": [
                { "type": "Microsoft.ManagedIdentity/userAssignedIdentities", "name": "[parameters('name')]" },
                {
                  "type": "Microsoft.Resources/deployments",
                  "name": "[format('{0}-vault', parameters('name'))]",
                  "properties": {
                    "template": {
                      "resources": [
                        { "type": "Microsoft.Authorization/roleAssignments", "name": "[guid(parameters('vaultName'))]" }
                      ]
                    }
                  }
                }
              ]
            }
            """);

        await Assert.That(resources.Identities).IsEquivalentTo(
        [
            "Microsoft.ManagedIdentity/userAssignedIdentities [parameters('name')]",
            "Microsoft.Resources/deployments [format('{0}-vault', parameters('name'))]",
            "Microsoft.Authorization/roleAssignments [format('{0}-vault', parameters('name'))]/[guid(parameters('vaultName'))]",
        ]);
    }

    [Test]
    public async Task ArmReadsSymbolicResourcesAndLeavesOutExistingOnes()
    {
        var resources = ArmResources.Read(
            """
            {
              "languageVersion": "2.0",
              "resources": {
                "app": { "existing": true, "type": "Microsoft.App/containerApps", "name": "[parameters('name')]" },
                "vault": { "type": "Microsoft.KeyVault/vaults", "name": "[variables('vaultName')]" }
              }
            }
            """);

        await Assert.That(resources.Identities).IsEquivalentTo(["Microsoft.KeyVault/vaults [variables('vaultName')]"]);
    }

    [Test]
    public async Task TheAzureTemplateHasItsVaultAppAndModulesResources()
    {
        var resources = ArmResources.Read(await global::Build.Bicep.BuildAsync(Path.Join(Root, "deploy", "azure", "main.bicep")));

        await Assert.That(resources.Identities).Contains("Microsoft.KeyVault/vaults [variables('vaultName')]");
        await Assert.That(resources.Identities).Contains("Microsoft.App/containerApps [parameters('name')]");
        await Assert.That(resources.Identities.Any(identity => identity.StartsWith("Microsoft.Authorization/roleAssignments [format('{0}-vault', parameters('name'))]/", StringComparison.Ordinal))).IsTrue();

        // kept-settings.bicep reads the app; it makes nothing
        await Assert.That(resources.Identities.Any(identity => identity.Contains("-kept-settings', parameters('name'))]/", StringComparison.Ordinal))).IsFalse();
    }
}
