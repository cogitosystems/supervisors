using System.Text.Json;

namespace Build;

/// <summary>
/// No variant carries another cloud's SDK (feature 0010 R1, R18; ADR-0055, ADR-0056): a cloud's packages are its
/// variant's alone, so <c>local</c> carries none, <c>azure</c> no AWS and <c>aws</c> no Azure. Read off the packages a
/// variant's project restored, its own and every one they bring, before its executable is published.
/// </summary>
internal static class CloudSdks
{
    /// <summary>Each cloud's packages, by the prefix of their names, and the variant they belong to.</summary>
    public static readonly IReadOnlyList<(string Prefix, string Variant)> Clouds = [("Azure.", "azure"), ("AWSSDK.", "aws")];

    /// <summary>Fails when <paramref name="variant"/>'s restored packages hold a cloud's SDK that isn't its own.</summary>
    public static void Check(string root, Variant variant)
    {
        var assets = Path.Join(root, variant.Project, "obj", "project.assets.json");
        if (!File.Exists(assets))
        {
            throw new BuildException($"{assets} is not there: {variant.Project} is restored before it is published.");
        }

        using var document = JsonDocument.Parse(File.ReadAllText(assets));
        var carried = OthersOf(variant.Name, document.RootElement.GetProperty("libraries").EnumerateObject().Select(library => library.Name.Split('/')[0]));
        if (carried.Count > 0)
        {
            throw new BuildException(
                $"The variant {variant.Name} ({variant.Project}) carries another cloud's SDK: {string.Join(", ", carried)}. A cloud's packages are its variant's alone (ADR-0055).");
        }
    }

    /// <summary>Of <paramref name="packages"/>, those of a cloud whose variant isn't <paramref name="variant"/>.</summary>
    public static IReadOnlyList<string> OthersOf(string variant, IEnumerable<string> packages) =>
        [
            .. packages
                .Where(package => Clouds.Any(cloud => package.StartsWith(cloud.Prefix, StringComparison.OrdinalIgnoreCase) && cloud.Variant != variant))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal),
        ];
}
