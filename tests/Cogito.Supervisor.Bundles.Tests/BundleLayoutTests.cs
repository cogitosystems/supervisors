using System.Text;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>A bundle's manifest, read as Setup reads it: a usable version and a runtime identifier, or a refusal.</summary>
public sealed class BundleLayoutTests : BundleFolderTest
{
    [Test]
    public async Task ABundlesManifestNamesItsVersionAndRuntimeIdentifier()
    {
        var layout = BundleLayout.Read(this.Folder);

        await Assert.That(layout.Version).IsEqualTo(Version);
        await Assert.That(layout.Rid).IsEqualTo("linux-arm64");
        await Assert.That(layout.SetupExecutable).IsEqualTo(Path.Join(this.Folder, "setup", "Cogito2.Gateway.Setup"));
        await Assert.That(layout.GatewayExecutable).IsEqualTo(Path.Join(this.Folder, "gateway", "Cogito2.Gateway.Host"));
    }

    [Test]
    public async Task AWindowsBundlesProgramsAreExecutables()
    {
        this.Replace(Bundle(Version, "win-x64"));

        var layout = BundleLayout.Read(this.Folder);

        await Assert.That(layout.SetupExecutable).IsEqualTo(Path.Join(this.Folder, "setup", "Cogito2.Gateway.Setup.exe"));
    }

    [Test]
    public async Task AFolderWithoutAManifestIsNotABundle()
    {
        File.Delete(Path.Combine(this.Folder, "manifest.json"));

        var refusal = Assert.Throws<BundleException>(() => BundleLayout.Read(this.Folder));

        await Assert.That(refusal.Message).Contains("it has no manifest.json");
    }

    [Test]
    [Arguments("not json", "is not a bundle's manifest")]
    [Arguments("""{ "rid": "linux-x64" }""", "names no version")]
    [Arguments("""{ "version": "../../etc", "rid": "linux-x64" }""", "names no version")]
    [Arguments("""{ "version": "0.3.0" }""", "names no runtime identifier")]
    public async Task AManifestWithoutAUsableVersionOrRuntimeIdentifierIsRefused(string manifest, string reason)
    {
        this.Write("manifest.json", Encoding.UTF8.GetBytes(manifest));

        var refusal = Assert.Throws<BundleException>(() => BundleLayout.Read(this.Folder));

        await Assert.That(refusal.Message).Contains(reason);
    }
}
