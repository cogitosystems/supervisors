using System.Text.Json;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// Feature 0059 (R6, ADR-0074): each official variant's <c>appsettings.json</c> names the production platform as the
/// address a bare token connects to, and the end-to-end test variant names none. Read from the repository, as shipped.
/// </summary>
public sealed class VariantAddressTests
{
    private const string Production = "https://api.cogito2.ai/";

    [Test]
    [Arguments("Local")]
    [Arguments("Aws")]
    [Arguments("Azure")]
    [Arguments("Gcp")]
    public async Task EachOfficialVariantNamesTheProductionPlatform(string variant)
    {
        await Assert.That(AddressIn(Path.Join(Repository(), "src", $"Cogito.Supervisor.{variant}", "appsettings.json"))).IsEqualTo(Production);
    }

    [Test]
    public async Task TheTestVariantNamesNone()
    {
        await Assert.That(AddressIn(Path.Join(Repository(), "tests", "Cogito.Supervisor.EndToEnd.Variant", "appsettings.json"))).IsNullOrEmpty();
    }

    private static string? AddressIn(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.TryGetProperty("Connection", out var connection) && connection.TryGetProperty("PlatformBaseUrl", out var address)
            ? address.GetString()
            : null;
    }

    // the folder holding src/ and tests/, above the test's own output
    private static string Repository()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Join(folder.FullName, "src")) && Directory.Exists(Path.Join(folder.FullName, "protocol")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository holding src/ and protocol/ is not above " + AppContext.BaseDirectory);
    }
}
