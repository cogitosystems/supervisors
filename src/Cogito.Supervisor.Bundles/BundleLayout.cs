// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/BundleLayout.cs (feature 0001, ADR-0007), over System.IO rather than Setup's
// host, refusing with a BundleException, and less Current and SetupLocation, which are where the running Setup is; and
// reading the manifest's launcher, which this repository's ADR-0062 adds.
// The ADRs it names are cogito2's.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// One harness version for one runtime identifier, as a folder: <c>manifest.json</c>, <c>SHA256SUMS</c>,
/// <c>SHA256SUMS.sig</c>, <c>gateway/</c> and <c>setup/</c>. cogito2's build builds and signs it (cogito2 feature 0009);
/// this is the layout Setup reads.
/// </summary>
public sealed partial record BundleLayout(string Root, string Version, string Rid)
{
    public const string ManifestName = "manifest.json";

    public const string GatewayFolder = "gateway";

    public const string SetupFolder = "setup";

    public const string GatewayProgram = "Cogito2.Gateway.Host";

    public const string SetupProgram = "Cogito2.Gateway.Setup";

    private bool ForWindows => this.Rid.StartsWith("win", StringComparison.Ordinal);

    public string GatewayPath => Path.Join(this.Root, GatewayFolder);

    public string SetupPath => Path.Join(this.Root, SetupFolder);

    /// <summary>The gateway's program in this version.</summary>
    public string GatewayExecutable => Path.Join(this.GatewayPath, this.Executable(GatewayProgram));

    /// <summary>This version's Setup.</summary>
    public string SetupExecutable => Path.Join(this.SetupPath, this.Executable(SetupProgram));

    /// <summary>
    /// The launcher contracts its Setup speaks, as its manifest's <c>launcher</c> states them (this repository's
    /// ADR-0062), or <see langword="null"/> when it states none it can be read as.
    /// </summary>
    public IReadOnlyList<string>? LauncherContracts { get; init; }

    /// <summary>The program's file name for this bundle's system.</summary>
    public string Executable(string program) => this.ForWindows ? program + ".exe" : program;

    /// <summary>Reads the bundle in <paramref name="root"/>, refusing one whose manifest names no usable version or runtime identifier.</summary>
    /// <exception cref="BundleException">The folder has no manifest, or it is not one, or it names no usable version or runtime identifier.</exception>
    public static BundleLayout Read(string root)
    {
        var path = Path.Join(root, ManifestName);
        if (!File.Exists(path))
        {
            throw new BundleException($"{root} is not a bundle: it has no {ManifestName}.");
        }

        var manifest = BundleManifest.Parse(path, File.ReadAllText(path));

        // the version becomes a folder's name, so it is held to what a version is made of
        if (manifest.Version is not { } version || !VersionPattern().IsMatch(version))
        {
            throw new BundleException($"{path} names no version Setup can use.");
        }

        return manifest.Rid is { Length: > 0 } rid
            ? new BundleLayout(root, version, rid) { LauncherContracts = manifest.LauncherContracts }
            : throw new BundleException($"{path} names no runtime identifier.");
    }

    [GeneratedRegex(@"^[0-9A-Za-z][0-9A-Za-z.+\-]{0,63}$")]
    private static partial Regex VersionPattern();
}

/// <summary>A bundle's <c>manifest.json</c>, as written: the harness version, its runtime identifier, and the launcher contracts its Setup speaks.</summary>
internal sealed record ManifestDocument(string? Version, string? Rid, JsonElement? Launcher);

/// <summary>The manifest, snake_case like every wire (cogito2 ADR-0098).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ManifestDocument))]
internal sealed partial class BundleJsonContext : JsonSerializerContext;
