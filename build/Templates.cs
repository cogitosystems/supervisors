using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using static SimpleExec.Command;

namespace Build;

internal enum TemplateKind
{
    Bicep,
    Terraform,
    CloudFormation,
}

/// <summary>A template an owner applies again to upgrade (ADR-0086): its folder, its kind, and its files there.</summary>
internal sealed record Template(string Folder, TemplateKind Kind, string[] Files);

/// <summary>
/// The target <c>templates</c> (feature 0072 R6, ADR-0086): an upgrade applies a release's template over what the
/// previous release's made, so a change must keep every resource's identity. It fails naming each resource of the
/// previous release's templates that <c>HEAD</c>'s no longer have, unless a <c>moved</c> block carries it or the
/// template's README names it under <em>Upgrading</em> in a version later than that release.
/// </summary>
internal static class Templates
{
    /// <summary>The templates checked, each with its README in its folder.</summary>
    internal static readonly Template[] All =
    [
        new("deploy/azure", TemplateKind.Bicep, ["main.bicep"]),
        new("deploy/gcp", TemplateKind.Terraform, ["*.tf"]),
        new("deploy/aws", TemplateKind.CloudFormation, ["supervisor.yaml"]),
    ];

    private static readonly Regex Release = new(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    internal static async Task CheckAsync(string root)
    {
        var tag = await PreviousReleaseAsync(root);
        if (tag is null)
        {
            Console.WriteLine("No release tag is merged into HEAD before it: there is no release to compare the templates with.");
            return;
        }

        var failures = new List<string>();
        var compared = 0;
        foreach (var template in All)
        {
            var files = await TagFilesAsync(root, tag, template.Folder);
            if (!files.Any(file => template.Files.Any(pattern => Matches(Path.GetFileName(file), pattern) && Path.GetDirectoryName(file)!.Replace('\\', '/') == template.Folder)))
            {
                Console.WriteLine($"{template.Folder}: {tag} had no template there, so there is nothing to compare.");
                continue;
            }

            var before = Directory.CreateTempSubdirectory("cogito-templates-");
            try
            {
                foreach (var file in files)
                {
                    var (text, _) = await ReadAsync("git", ["show", $"{tag}:{file}"], workingDirectory: root);
                    var path = Path.Join(before.FullName, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, text);
                }

                var then = await ReadResourcesAsync(template, Path.Join(before.FullName, template.Folder));
                var now = await ReadResourcesAsync(template, Path.Join(root, template.Folder));
                var readme = Path.Join(root, template.Folder, "README.md");
                var upgrading = Upgrading.Read(File.Exists(readme) ? await File.ReadAllTextAsync(readme) : string.Empty);

                var advice = template.Kind is TemplateKind.Terraform ? "add a moved block, or name it" : "keep it, or name it";
                failures.AddRange(Missing(then, now, upgrading, tag)
                    .Select(identity => $"{template.Folder}: {identity}, in {tag}, is gone: {advice} under Upgrading in {template.Folder}/README.md"));
                compared += then.Identities.Count;
            }
            finally
            {
                before.Delete(recursive: true);
            }
        }

        if (failures.Count > 0)
        {
            throw new BuildException(
                $"An upgrade from {tag} would lose what these resources keep (ADR-0086):\n  {string.Join("\n  ", failures)}");
        }

        Console.WriteLine($"The templates keep each of the {compared} resources {tag}'s made (ADR-0086).");
    }

    /// <summary>
    /// The highest release tag (<c>major.minor.patch</c>) merged into <c>HEAD</c> and not pointing at it, or
    /// <see langword="null"/> when there is none, as in a fork without the tags.
    /// </summary>
    internal static async Task<string?> PreviousReleaseAsync(string root)
    {
        var (tags, _) = await ReadAsync("git", ["tag", "--merged", "HEAD", "--no-contains", "HEAD"], workingDirectory: root);
        return tags.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => Release.IsMatch(tag))
            .MaxBy(Version.Parse);
    }

    /// <summary>
    /// Each identity <paramref name="before"/> had that <paramref name="now"/> lacks, unless a <c>moved</c> block in
    /// <paramref name="now"/> takes it to one present, or <paramref name="upgrading"/> names it in a version after
    /// <paramref name="tag"/>.
    /// </summary>
    internal static IReadOnlyList<string> Missing(Resources before, Resources now, Upgrading upgrading, string tag) =>
        [.. before.Identities
            .Where(identity => !now.Identities.Contains(identity))
            .Where(identity => !(now.Moved.TryGetValue(identity, out var to) && now.Identities.Contains(to)))
            .Where(identity => !upgrading.Excuses(identity, tag))
            .Order(StringComparer.Ordinal)];

    private static async Task<Resources> ReadResourcesAsync(Template template, string folder)
    {
        var files = template.Files
            .SelectMany(pattern => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern) : [])
            .Order(StringComparer.Ordinal)
            .ToList();

        return template.Kind switch
        {
            TemplateKind.Terraform => TerraformResources.Read(files.Select(File.ReadAllText)),
            TemplateKind.CloudFormation => CloudFormationResources.Read(string.Concat(files.Select(File.ReadAllText))),
            TemplateKind.Bicep => ArmResources.Read(await Bicep.BuildAsync(files.Single())),
            _ => throw new ArgumentOutOfRangeException(nameof(template)),
        };
    }

    // the tag's files in the folder, as paths from the root with forward slashes
    private static async Task<IReadOnlyList<string>> TagFilesAsync(string root, string tag, string folder)
    {
        var (list, _) = await ReadAsync("git", ["ls-tree", "-r", "--name-only", tag, "--", $"{folder}/"], workingDirectory: root);
        return list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool Matches(string name, string pattern) =>
        pattern.StartsWith('*') ? name.EndsWith(pattern[1..], StringComparison.Ordinal) : name == pattern;
}

/// <summary>A template's resource identities, and (Terraform) its <c>moved</c> blocks, from each address to its new one.</summary>
internal sealed record Resources(IReadOnlySet<string> Identities, IReadOnlyDictionary<string, string> Moved)
{
    internal static Resources Of(IEnumerable<string> identities) =>
        new(identities.ToHashSet(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>Terraform's resources as <c>&lt;type&gt;.&lt;name&gt;</c>, a <c>count</c> or <c>for_each</c> block's instances the block.</summary>
internal static partial class TerraformResources
{
    internal static Resources Read(IEnumerable<string> texts)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var moved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            foreach (Match resource in ResourceBlock().Matches(text))
            {
                identities.Add($"{resource.Groups[1].Value}.{resource.Groups[2].Value}");
            }

            foreach (Match block in MovedBlock().Matches(text))
            {
                var from = MovedFrom().Match(block.Groups[1].Value);
                var to = MovedTo().Match(block.Groups[1].Value);
                if (from.Success && to.Success)
                {
                    moved[from.Groups[1].Value] = to.Groups[1].Value;
                }
            }
        }

        return new Resources(identities, moved);
    }

    [GeneratedRegex(@"^resource\s+""([^""]+)""\s+""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex ResourceBlock();

    [GeneratedRegex(@"^moved\s*\{([^}]*)\}", RegexOptions.Multiline)]
    private static partial Regex MovedBlock();

    [GeneratedRegex(@"\bfrom\s*=\s*([^\s}]+)")]
    private static partial Regex MovedFrom();

    [GeneratedRegex(@"\bto\s*=\s*([^\s}]+)")]
    private static partial Regex MovedTo();
}

/// <summary>
/// CloudFormation's resources as <c>&lt;logical id&gt; &lt;Type&gt;</c>: the keys two spaces in under the top-level
/// <c>Resources:</c>, each with its <c>Type:</c> four spaces in.
/// </summary>
internal static partial class CloudFormationResources
{
    internal static Resources Read(string yaml)
    {
        var identities = new List<string>();
        var inResources = false;
        string? logicalId = null;
        foreach (var line in yaml.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            if (!char.IsWhiteSpace(line[0]))
            {
                inResources = line.TrimEnd() == "Resources:";
                logicalId = null;
                continue;
            }

            if (!inResources)
            {
                continue;
            }

            if (LogicalId().Match(line) is { Success: true } key)
            {
                logicalId = key.Groups[1].Value;
            }
            else if (logicalId is not null && TypeLine().Match(line) is { Success: true } type)
            {
                identities.Add($"{logicalId} {type.Groups[1].Value.Trim('"', '\'')}");
                logicalId = null;
            }
        }

        return Resources.Of(identities);
    }

    [GeneratedRegex(@"^  ([A-Za-z0-9]+):\s*$")]
    private static partial Regex LogicalId();

    [GeneratedRegex(@"^    Type:\s*(\S+)\s*$")]
    private static partial Regex TypeLine();
}

/// <summary>
/// ARM's resources, from <c>bicep build</c>'s JSON, as <c>&lt;type&gt; &lt;name expression&gt;</c>; a nested
/// deployment's (a module's) prefixed with the deployment's <c>&lt;name expression&gt;/</c>. Existing resources, which
/// a template reads and doesn't make, aren't its.
/// </summary>
internal static class ArmResources
{
    internal static Resources Read(string armJson)
    {
        using var document = JsonDocument.Parse(armJson);
        var identities = new List<string>();
        Walk(document.RootElement, string.Empty, identities);
        return Resources.Of(identities);
    }

    private static void Walk(JsonElement template, string prefix, List<string> identities)
    {
        if (!template.TryGetProperty("resources", out var resources))
        {
            return;
        }

        // an array, or, from languageVersion 2.0, an object of symbolic names
        var each = resources.ValueKind == JsonValueKind.Object
            ? resources.EnumerateObject().Select(property => property.Value)
            : resources.EnumerateArray();

        foreach (var resource in each)
        {
            if (resource.TryGetProperty("existing", out var existing) && existing.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var type = resource.GetProperty("type").GetString()!;
            var name = resource.GetProperty("name").GetString()!;
            identities.Add($"{type} {prefix}{name}");

            if (type.Equals("Microsoft.Resources/deployments", StringComparison.OrdinalIgnoreCase)
                && resource.TryGetProperty("properties", out var properties)
                && properties.TryGetProperty("template", out var nested))
            {
                Walk(nested, $"{prefix}{name}/", identities);
            }
        }
    }
}

/// <summary>The Bicep CLI that the build program's package <c>Azure.Bicep.CommandLine.&lt;rid&gt;</c> restored.</summary>
internal static class Bicep
{
    internal static string Path =>
        typeof(Bicep).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(attribute => attribute.Key == "BicepPath")?.Value is { Length: > 0 } path
            ? path
            : throw new BuildException("The build program knows no Bicep CLI: restore build/Build.csproj, which takes it from Azure.Bicep.CommandLine.<rid>.");

    internal static async Task<string> BuildAsync(string file)
    {
        var bicep = Path;
        if (!OperatingSystem.IsWindows())
        {
            // a package's files are extracted without their execute bit
            var mode = File.GetUnixFileMode(bicep);
            if (!mode.HasFlag(UnixFileMode.UserExecute))
            {
                File.SetUnixFileMode(bicep, mode | UnixFileMode.UserExecute);
            }
        }

        var (json, _) = await ReadAsync(bicep, ["build", file, "--stdout"]);
        return json;
    }
}

/// <summary>
/// A template README's <em>Upgrading</em> section: under each <c>### &lt;version&gt;</c>, the identities it names in
/// backticks, resources that version doesn't keep.
/// </summary>
internal sealed partial record Upgrading(IReadOnlyDictionary<Version, IReadOnlySet<string>> Named)
{
    internal static Upgrading Read(string readme)
    {
        var named = new Dictionary<Version, HashSet<string>>();
        var inUpgrading = false;
        HashSet<string>? current = null;
        foreach (var line in readme.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inUpgrading = line[3..].Trim() == "Upgrading";
                current = null;
            }
            else if (inUpgrading && line.StartsWith("### ", StringComparison.Ordinal))
            {
                // a heading that isn't a version (major.minor.patch) names nothing
                current = null;
                if (Version.TryParse(line[4..].Trim(), out var version) && version.Build >= 0 && version.Revision < 0)
                {
                    current = named.TryGetValue(version, out var known) ? known : named[version] = new HashSet<string>(StringComparer.Ordinal);
                }
            }
            else if (current is not null)
            {
                foreach (Match code in Code().Matches(line))
                {
                    current.Add(code.Groups[1].Value);
                }
            }
        }

        return new Upgrading(named.ToDictionary(entry => entry.Key, IReadOnlySet<string> (entry) => entry.Value));
    }

    /// <summary>Whether a version later than <paramref name="tag"/> names <paramref name="identity"/>.</summary>
    internal bool Excuses(string identity, string tag)
    {
        var release = Version.Parse(tag);
        return this.Named.Any(entry => entry.Key > release && entry.Value.Contains(identity));
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Code();
}
