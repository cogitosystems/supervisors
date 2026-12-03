using System.Security.Cryptography;
using Cogito.Supervisor.Bundles;

namespace Build;

/// <summary>
/// The inputs a tag publishes for the releases repository (feature 0012 R2, R4; ADR-0014), gathered into
/// <c>artifacts/inputs/</c>: every variant's archive for every runtime identifier, <c>install-&lt;version&gt;.sh</c> with
/// the bundle keys and the download host written in, <c>supervisor.pem</c> holding those same keys, and <c>SHA256SUMS</c>
/// over them, as <c>sha256sum</c> writes it.
/// Nothing here is signed: the releases repository signs what it composes (ADR-0015).
/// </summary>
internal static class Inputs
{
    public const string Sums = "SHA256SUMS";

    /// <summary>
    /// The installer's keys, which the releases repository signs a supervisor archive only with one of (releases
    /// ADR-0006): each a SubjectPublicKeyInfo PEM, in <see cref="BundleKeys"/>' order, as cogito2 writes its
    /// <c>bundle.pem</c>; so the two are the same bytes while <see cref="BundleKeys"/> is cogito2's list.
    /// </summary>
    public const string Keys = "supervisor.pem";

    public static async Task GatherAsync(string root, string artifacts, IReadOnlyList<Variant> variants)
    {
        var folder = Path.Join(artifacts, "inputs");
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);

        if (variants.Count == 0)
        {
            throw new BuildException("No project declares a variant (<SupervisorVariant>, ADR-0024): a tag's inputs have nothing to hold.");
        }

        var versions = variants.Select(variant => Archive.VersionOf(root, variant)).Distinct().ToList();
        if (versions.Count != 1)
        {
            throw new BuildException($"The variants are built at {string.Join(" and ", versions)}: a tag's inputs are of one version.");
        }

        var version = versions[0];
        foreach (var variant in variants)
        {
            foreach (var rid in Archive.Rids)
            {
                var archive = Archive.PathOf(artifacts, variant, version, rid);
                if (!File.Exists(archive))
                {
                    throw new BuildException($"There is no {archive}: the target archive writes it.");
                }

                File.Copy(archive, Path.Join(folder, Path.GetFileName(archive)));
            }
        }

        var installer = Path.Join(folder, $"install-{version}.sh");
        var keys = BundleKeys.All.Select(key => new InstallerKey(key.Id, key.Pem)).ToList();
        await File.WriteAllTextAsync(installer, InstallScript.Write(InstallScript.TemplateAt(root), keys, InstallScript.Downloads));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(installer, File.GetUnixFileMode(installer) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        Console.WriteLine($"Installer {installer}: the bundle keys {string.Join(", ", keys.Select(key => key.Id))}, downloading from {InstallScript.Downloads}");

        await File.WriteAllTextAsync(Path.Join(folder, Keys), KeysOf(BundleKeys.All));

        var sums = Directory.GetFiles(folder)
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal)
            .Select(name => $"{Sha256Of(Path.Join(folder, name))}  {name}\n");
        await File.WriteAllTextAsync(Path.Join(folder, Sums), string.Concat(sums));
        Console.WriteLine($"Inputs for {version} in {folder}:\n{await File.ReadAllTextAsync(Path.Join(folder, Sums))}");
    }

    /// <summary><see cref="Keys"/>' contents: each key's PEM, trimmed, a line break after it.</summary>
    public static string KeysOf(IEnumerable<BundleKey> keys) => string.Concat(keys.Select(key => key.Pem.Trim() + "\n"));

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
