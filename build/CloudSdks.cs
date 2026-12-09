using System.Text.Json;

namespace Build;

/// <summary>
/// A variant carries only the clouds its project declares (ADR-0060; feature 0010 R1, R18; ADR-0055, ADR-0056): a known
/// cloud's packages are in a variant's executable only when its <c>&lt;SupervisorClouds&gt;</c> names that cloud, so
/// <c>local</c> carries none, <c>azure</c> no AWS and <c>aws</c> no Azure, and a fork's variant carries what it declares.
/// Read off the packages a variant's project restored, its own and every one they bring, before its executable is
/// published.
/// </summary>
internal static class CloudSdks
{
    /// <summary>The clouds the build knows: each one's name, as a variant declares it, and the prefix of its packages' names.</summary>
    public static readonly IReadOnlyList<(string Name, string Prefix)> Clouds = [("azure", "Azure."), ("aws", "AWSSDK."), ("gcp", "Google.Cloud.")];

    /// <summary>The names of the clouds the build knows, in order.</summary>
    public static IReadOnlyList<string> Known => [.. Clouds.Select(cloud => cloud.Name).Order(StringComparer.Ordinal)];

    /// <summary>Fails when <paramref name="variant"/>'s restored packages hold a known cloud's SDK it doesn't declare.</summary>
    public static void Check(string root, Variant variant)
    {
        var assets = Path.Join(root, variant.Project, "obj", "project.assets.json");
        if (!File.Exists(assets))
        {
            throw new BuildException($"{assets} is not there: {variant.Project} is restored before it is published.");
        }

        using var document = JsonDocument.Parse(File.ReadAllText(assets));
        var undeclared = Undeclared(variant.Clouds, document.RootElement.GetProperty("libraries").EnumerateObject().Select(library => library.Name.Split('/')[0]));
        if (undeclared.Count > 0)
        {
            var allowing = string.Join(';', variant.Clouds.Concat(undeclared.Select(cloud => cloud.Cloud)));
            throw new BuildException(
                $"The variant {variant.Name} ({variant.Project}) carries {string.Join(" and ", undeclared.Select(cloud => $"{cloud.Cloud}'s SDK: {string.Join(", ", cloud.Packages)}"))}. " +
                $"A variant carries only the clouds its project declares: declare <SupervisorClouds>{allowing}</SupervisorClouds> in its project if it should (ADR-0060).");
        }
    }

    /// <summary>
    /// Of <paramref name="packages"/>, those of each known cloud not in <paramref name="declared"/>, by cloud, in the order
    /// of <see cref="Clouds"/>; a cloud with none is left out.
    /// </summary>
    public static IReadOnlyList<(string Cloud, IReadOnlyList<string> Packages)> Undeclared(IReadOnlyCollection<string> declared, IEnumerable<string> packages)
    {
        var names = packages.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        return
        [
            .. Clouds
                .Where(cloud => !declared.Contains(cloud.Name))
                .Select(cloud => (cloud.Name, (IReadOnlyList<string>)[.. names.Where(package => package.StartsWith(cloud.Prefix, StringComparison.OrdinalIgnoreCase))]))
                .Where(cloud => cloud.Item2.Count > 0),
        ];
    }
}
