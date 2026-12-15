using System.Text.RegularExpressions;
using Build;

namespace Cogito.Supervisor.Build.Tests;

/// <summary>
/// Each cloud template tells its supervisor's container where it is deployed, <c>Deployment__&lt;key&gt;</c>, each key of
/// its kind from the template's own value (feature 0079 R3–R5, ADR-0090), and the supervisor reports it.
/// </summary>
public sealed class DeploymentTemplateTests
{
    private static readonly string Root = Repository.Root();

    // R3: the worker pool's container
    [Test]
    [Arguments("project", "var.project")]
    [Arguments("region", "var.region")]
    public async Task TheGcpTemplateSetsEachKey(string key, string value)
    {
        var template = await File.ReadAllTextAsync(Path.Join(Root, "deploy", "gcp", "main.tf"));
        var pool = template[template.IndexOf("resource \"google_cloud_run_v2_worker_pool\" \"supervisor\"", StringComparison.Ordinal)..];

        await Assert.That(Regex.IsMatch(pool, $@"env \{{\s*name\s*=\s*""Deployment__{key}""\s*value\s*=\s*{Regex.Escape(value)}\s*\}}")).IsTrue();
    }

    // R4: the container app's one container
    [Test]
    [Arguments("resource_group", "resourceGroup().name")]
    [Arguments("name", "name")]
    [Arguments("harness_group", "harnessGroup")]
    public async Task TheAzureTemplateSetsEachKey(string key, string value)
    {
        var template = await File.ReadAllTextAsync(Path.Join(Root, "deploy", "azure", "main.bicep"));

        await Assert.That(Regex.IsMatch(template, $@"name: 'Deployment__{key}'\s*value: {Regex.Escape(value)}\s*\}}")).IsTrue();
    }

    // R5: the supervisor's container, not the check's, which sends no host report
    [Test]
    [Arguments("stack", "!Ref AWS::StackName")]
    [Arguments("region", "!Ref AWS::Region")]
    [Arguments("store_name", "!If [StoreNamed, !Ref StoreName, !Ref AWS::StackName]")]
    [Arguments("settings_parameter", "!Ref SettingsParameter")]
    public async Task TheAwsTemplateSetsEachKeyOnTheSupervisor(string key, string value)
    {
        var template = (await File.ReadAllTextAsync(Path.Join(Root, "deploy", "aws", "supervisor.yaml"))).ReplaceLineEndings("\n");
        var start = template.IndexOf("- Name: supervisor\n", StringComparison.Ordinal);
        var supervisor = template[start..template.IndexOf("- Name: check\n", start, StringComparison.Ordinal)];

        await Assert.That(supervisor).Contains($"- {{ Name: Deployment__{key}, Value: {value} }}");
        await Assert.That(template.Split($"Deployment__{key},").Length).IsEqualTo(2);
    }
}
