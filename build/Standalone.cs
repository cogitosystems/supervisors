using System.Text.Json;
using System.Xml.Linq;
using static SimpleExec.Command;

namespace Build;

/// <summary>
/// The repository stands alone (feature 0004 R6): no project's <c>ProjectReference</c>, linked <c>Compile</c> item or
/// <c>Import</c> resolves outside it (the .NET SDK's and restored packages' own files aside), and every package its
/// restore resolves comes from nuget.org, except those on <see cref="AllowList"/>.
/// </summary>
internal static class Standalone
{
    /// <summary>
    /// The packages that may come from another source. Empty since feature 0001 removed the private feed's last package:
    /// a public repository restores from nuget.org alone (#13).
    /// </summary>
    public static readonly string[] AllowList = [];

    private const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    public static async Task CheckAsync(string root, string solution)
    {
        await RunAsync("dotnet", ["restore", solution]);

        var projects = XDocument.Load(solution)
            .Descendants("Project")
            .Select(project => Path.GetFullPath(Path.Join(root, (string)project.Attribute("Path")!)))
            .Append(Path.GetFullPath(Path.Join(root, "build", "Build.csproj")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var failures = new List<string>();
        foreach (var project in projects)
        {
            var name = Path.GetRelativePath(root, project).Replace('\\', '/');
            var evaluated = await EvaluateAsync(project);
            var allowed = new[] { root, evaluated.NetCoreRoot, evaluated.NuGetPackageRoot }.Where(folder => folder.Length > 0).ToList();

            foreach (var (kind, identity, path) in evaluated.References.Where(reference => !allowed.Any(folder => Repository.IsUnder(reference.Path, folder))))
            {
                failures.Add(identity == path
                    ? $"{name}: the {kind} {path} is outside the repository."
                    : $"{name}: the {kind} {identity} resolves to {path}, outside the repository.");
            }

            foreach (var import in await ImportsAsync(project))
            {
                if (!allowed.Any(folder => Repository.IsUnder(import, folder)))
                {
                    failures.Add($"{name}: it imports {import}, outside the repository.");
                }
            }

            foreach (var (package, source) in Packages(evaluated))
            {
                if (source != NuGetOrg && !AllowList.Contains(package, StringComparer.OrdinalIgnoreCase))
                {
                    failures.Add($"{name}: the package {package} comes from {source}, not nuget.org, and is not on the allow-list in build/Standalone.cs.");
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new BuildException($"The repository does not stand alone:\n  {string.Join("\n  ", failures.Distinct())}");
        }

        Console.WriteLine($"The {projects.Count} projects stand alone: every reference and import is in the repository, and every package is from nuget.org or the allow-list.");
    }

    private static async Task<Evaluation> EvaluateAsync(string project)
    {
        var (json, _) = await ReadAsync(
            "dotnet",
            ["msbuild", project, "-getProperty:NetCoreRoot", "-getProperty:NuGetPackageRoot", "-getProperty:ProjectAssetsFile", "-getItem:ProjectReference", "-getItem:Compile"]);

        using var document = JsonDocument.Parse(json);
        var properties = document.RootElement.GetProperty("Properties");
        var items = document.RootElement.GetProperty("Items");

        IEnumerable<(string Kind, string Identity, string Path)> Of(string kind) =>
            items.TryGetProperty(kind, out var list)
                ? list.EnumerateArray().Select(item => (kind, item.GetProperty("Identity").GetString()!, item.GetProperty("FullPath").GetString()!)).ToList()
                : [];

        return new Evaluation(
            properties.GetProperty("NetCoreRoot").GetString() ?? string.Empty,
            properties.GetProperty("NuGetPackageRoot").GetString() ?? string.Empty,
            properties.GetProperty("ProjectAssetsFile").GetString() ?? string.Empty,
            [.. Of("ProjectReference"), .. Of("Compile")]);
    }

    // Every file the project imports, as the preprocessed project names them: each import's comment holds its full path.
    private static async Task<IReadOnlyList<string>> ImportsAsync(string project)
    {
        var preprocessed = Path.GetTempFileName();
        try
        {
            await ReadAsync("dotnet", ["msbuild", project, $"-preprocess:{preprocessed}"]);
            return [.. File.ReadLines(preprocessed)
                .Select(line => line.Trim())
                .Where(line => Path.IsPathFullyQualified(line) && File.Exists(line) && !string.Equals(Path.GetFullPath(line), project, StringComparison.OrdinalIgnoreCase))
                .Distinct()];
        }
        finally
        {
            File.Delete(preprocessed);
        }
    }

    // Each package the restore resolved, and the source it was downloaded from, as NuGet recorded it beside the package.
    private static IEnumerable<(string Package, string Source)> Packages(Evaluation evaluated)
    {
        if (!File.Exists(evaluated.ProjectAssetsFile))
        {
            throw new BuildException($"{evaluated.ProjectAssetsFile} is not there: the restore did not write it.");
        }

        using var assets = JsonDocument.Parse(File.ReadAllBytes(evaluated.ProjectAssetsFile));
        var packages = new List<(string, string)>();
        foreach (var library in assets.RootElement.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() != "package")
            {
                continue;
            }

            var package = library.Name[..library.Name.IndexOf('/')];
            var folder = library.Value.GetProperty("path").GetString()!;
            var metadata = Path.Join(evaluated.NuGetPackageRoot, folder, ".nupkg.metadata");
            using var recorded = JsonDocument.Parse(File.ReadAllBytes(metadata));
            packages.Add((package, recorded.RootElement.TryGetProperty("source", out var source) ? source.GetString() ?? "an unknown source" : "an unknown source"));
        }

        return packages;
    }

    private sealed record Evaluation(
        string NetCoreRoot,
        string NuGetPackageRoot,
        string ProjectAssetsFile,
        IReadOnlyList<(string Kind, string Identity, string Path)> References);
}
