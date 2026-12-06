using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Build;

/// <summary>
/// The supervisor archives (feature 0004 R4, feature 0003 R5): per variant and runtime identifier,
/// <c>supervisor-&lt;variant&gt;-&lt;version&gt;-&lt;rid&gt;.tar.gz</c> holding <c>cogito-supervisor</c> (self-contained,
/// one file), <c>appsettings.json</c>, <c>supervisor.sh</c> when the variant's publish writes one (feature 0004 R4, as
/// amended: a container-only variant ships none), <c>cogito-launcher</c> when the variant's publish writes one (feature
/// 0040 R5: <c>local</c>'s) and <c>inputs.json</c> (feature 0012 R1), the programs <c>0755</c> and the rest <c>0644</c>,
/// every entry root's, whatever file system the build ran on. No Setup (feature 0004 D6, cogitosystems/releases ADR-0008).
/// </summary>
internal static class Archive
{
    /// <summary>Every variant's binary (feature 0003 D4).</summary>
    public const string Program = "cogito-supervisor";

    /// <summary><c>local</c>'s launcher, which its publish writes beside the supervisor (feature 0040, ADR-0061).</summary>
    public const string Launcher = "cogito-launcher";

    public static readonly string[] Rids = ["linux-x64", "linux-arm64"];

    private const UnixFileMode Runnable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    // each file of an archive, whether it is a program, and whether the archive holds it only when the publish wrote it
    private static readonly (string Name, bool Program, bool Optional)[] Files =
        [(Program, true, false), (Launcher, true, true), ("appsettings.json", false, false), ("supervisor.sh", true, true), (InputsFile, false, false)];

    /// <summary>What the archive is, for the releases repository (feature 0012 R1, ADR-0014).</summary>
    private const string InputsFile = "inputs.json";

    public static string PathOf(string artifacts, Variant variant, string version, string rid) =>
        Path.Join(artifacts, "archives", $"supervisor-{variant.Name}-{version}-{rid}.tar.gz");

    /// <summary>Writes the archives of <paramref name="variants"/>, as their projects declare them (ADR-0024).</summary>
    public static async Task BuildAsync(string root, string artifacts, IReadOnlyList<Variant> variants)
    {
        var commit = await CommitAsync(root);
        foreach (var variant in variants)
        {
            var version = VersionOf(root, variant);
            foreach (var rid in Rids)
            {
                var output = await PublishAsync(root, artifacts, variant, rid);

                await File.WriteAllTextAsync(Path.Join(output, InputsFile), InputsOf(variant, version, rid, commit));

                var archive = PathOf(artifacts, variant, version, rid);
                await PackAsync(output, archive);
                Console.WriteLine($"Supervisor archive {archive}: SHA-256 {Sha256Of(archive)}");
            }
        }
    }

    /// <summary>
    /// Publishes <paramref name="variant"/> for <paramref name="rid"/> into <c>artifacts/publish/&lt;variant&gt;/&lt;rid&gt;</c>
    /// with its project's own publish settings (self-contained, one file), answering the folder: the one step that makes
    /// a variant's executable, whether an archive or an image carries it (ADR-0022).
    /// </summary>
    public static async Task<string> PublishAsync(string root, string artifacts, Variant variant, string rid)
    {
        var output = Path.Join(artifacts, "publish", variant.Name, rid);
        if (Directory.Exists(output))
        {
            Directory.Delete(output, recursive: true);
        }

        var project = Path.Join(root, variant.Project, Path.GetFileName(variant.Project) + ".csproj");
        await SimpleExec.Command.RunAsync("dotnet", ["publish", project, "-c", "Release", "-r", rid, "-o", output]);
        CloudSdks.Check(root, variant);
        return output;
    }

    /// <summary>The commit built.</summary>
    public static async Task<string> CommitAsync(string root)
    {
        var (commit, _) = await SimpleExec.Command.ReadAsync("git", ["rev-parse", "HEAD"], workingDirectory: root);
        return commit.Trim();
    }

    /// <summary>
    /// <c>inputs.json</c>: <c>{ "kind": "supervisor", "variant", "version", "rid", "commit" }</c>, which the releases
    /// repository reads to know what it composes (ADR-0014).
    /// </summary>
    public static string InputsOf(Variant variant, string version, string rid, string commit) =>
        new JsonObject
        {
            ["kind"] = "supervisor",
            ["variant"] = variant.Name,
            ["version"] = version,
            ["rid"] = rid,
            ["commit"] = commit,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n";

    /// <summary>The version of the variant the target build built: MinVer's, from this repository's tags.</summary>
    /// <param name="rid">The runtime identifier it was published for, whose build is read instead; none for the target build's.</param>
    public static string VersionOf(string root, Variant variant, string? rid = null)
    {
        var assembly = Path.Join(root, variant.Project, "bin", "Release", "net10.0", rid ?? string.Empty, Program + ".dll");
        if (!File.Exists(assembly))
        {
            throw new BuildException($"{assembly} is not built: the version is read off the Release build (the target build, or the publish).");
        }

        var version = FileVersionInfo.GetVersionInfo(assembly).ProductVersion
            ?? throw new BuildException($"{assembly} has no informational version.");
        return version.Split('+')[0];
    }

    private static async Task PackAsync(string folder, string archive)
    {
        var time = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        await using var output = File.Create(archive);
        await using var gzip = new GZipStream(output, CompressionLevel.Optimal);
        await using var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);

        foreach (var (name, program, optional) in Files)
        {
            var path = Path.Join(folder, name);
            if (!File.Exists(path))
            {
                if (optional)
                {
                    Console.WriteLine($"{folder} holds no {name}, so {Path.GetFileName(archive)} holds none.");
                    continue;
                }

                throw new BuildException($"{folder} holds no {name}: the publish did not write it.");
            }

            await using var contents = File.OpenRead(path);
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                Mode = program ? Runnable : Readable,
                ModificationTime = time,
                Uid = 0,
                Gid = 0,
                UserName = "root",
                GroupName = "root",
                DataStream = contents,
            });
        }
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
