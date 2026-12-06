using System.Text.Json;

namespace Build;

/// <summary>
/// A variant (ADR-0009): its name, as its archive or image is named, the folder of its executable project, from the
/// repository's root, whether it runs as an image, and the clouds whose packages it carries (ADR-0060).
/// </summary>
internal sealed record Variant(string Name, string Project, bool Container, IReadOnlyList<string> Clouds);

/// <summary>
/// The variants, as their projects declare them (ADR-0024): <c>Directory.Build.targets</c> writes
/// <c>artifacts/variants/&lt;project&gt;.json</c> for each project under <c>src/</c> with a <c>SupervisorVariant</c>, so
/// nothing here lists them and a fork adds one without editing <c>build/</c>. The target <c>build</c> empties the folder
/// first, so it holds what the last build declared. A variant's <c>SupervisorClouds</c> are checked here against the
/// clouds the build knows (ADR-0060), so every target that lists variants refuses one it doesn't.
/// </summary>
internal static class Variants
{
    public static string Folder(string artifacts) => Path.Join(artifacts, "variants");

    /// <summary>Empties the folder, before a build writes it again: a variant removed since leaves nothing behind.</summary>
    public static void Clear(string artifacts)
    {
        var folder = Folder(artifacts);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
    }

    /// <summary>The variants the last build declared, by name; refusing two of one name, or a cloud the build doesn't know.</summary>
    public static IReadOnlyList<Variant> Read(string artifacts)
    {
        var folder = Folder(artifacts);
        if (!Directory.Exists(folder))
        {
            throw new BuildException($"There is no {folder}: the target build writes it.");
        }

        var variants = Directory.GetFiles(folder, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(ReadOne)
            .OrderBy(variant => variant.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var repeated in variants.GroupBy(variant => variant.Name).Where(group => group.Count() > 1))
        {
            throw new BuildException(
                $"{string.Join(" and ", repeated.Select(variant => variant.Project))} each declare the variant {repeated.Key}: a variant's name is its own (ADR-0024).");
        }

        foreach (var variant in variants)
        {
            var unknown = variant.Clouds.Where(cloud => !CloudSdks.Known.Contains(cloud)).ToList();
            if (unknown.Count > 0)
            {
                throw new BuildException(
                    $"{variant.Project} declares the cloud{(unknown.Count > 1 ? "s" : string.Empty)} {string.Join(" and ", unknown)} in <SupervisorClouds>: the clouds this build knows are {string.Join(" and ", CloudSdks.Known)} (ADR-0060).");
            }
        }

        Console.WriteLine(
            variants.Count == 0
                ? "Variants: none declared (<SupervisorVariant> in a project under src/)."
                : $"Variants: {string.Join(", ", variants.Select(variant => $"{variant.Name} ({variant.Project}{(variant.Container ? ", container" : string.Empty)}{(variant.Clouds.Count > 0 ? $", clouds {string.Join(" ", variant.Clouds)}" : string.Empty)})"))}.");
        return variants;
    }

    private static Variant ReadOne(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            return new Variant(
                root.GetProperty("name").GetString()!,
                root.GetProperty("project").GetString()!,
                root.GetProperty("container").GetBoolean(),
                [.. root.GetProperty("clouds").EnumerateArray().Select(cloud => cloud.GetString()!)]);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new BuildException($"{path} is not a variant's declaration ({ex.Message}): run the target build again.");
        }
    }
}
