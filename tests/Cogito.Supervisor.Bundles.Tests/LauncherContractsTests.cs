using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>
/// Feature 0040, R6 (ADR-0062): the launcher contracts a bundle's manifest states, read from the folder and from the
/// <c>.tar.gz</c> as downloaded, and whether a supervisor speaking <see cref="LauncherContracts.Current"/> drives it.
/// </summary>
public sealed class LauncherContractsTests : BundleFolderTest
{
    [Test]
    [Arguments(null, true)]
    [Arguments(new[] { "2.5" }, true)]
    [Arguments(new[] { "2.4" }, true)]
    [Arguments(new[] { "2.6", "3.0" }, true)]
    [Arguments(new[] { "3.0" }, false)]
    [Arguments(new[] { "1.0", "3.1" }, false)]
    [Arguments(new string[0], false)]
    public async Task ASetupIsDrivenWhenItStatesNoneOrOneOfTheSameMajor(string[]? stated, bool driven)
    {
        await Assert.That(LauncherContracts.Speaks(stated, "2.5")).IsEqualTo(driven);
    }

    [Test]
    public async Task ARefusalNamesTheReleaseBothContractsAndTheMajorThatInstallsIt()
    {
        await Assert.That(LauncherContracts.Refusal("echo 1.4.0", ["3.0"], "2.5")).IsEqualTo(
            "Harness release echo 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.5: a supervisor release that speaks 3 installs it.");
        await Assert.That(LauncherContracts.Refusal("1.4.0", ["3.0", "4.1"], "2.5")).IsEqualTo(
            "Harness release 1.4.0's Setup speaks launcher contracts 3.0 and 4.1, and this supervisor speaks 2.5: a supervisor release that speaks 3 or 4 installs it.");
    }

    [Test]
    public async Task TheContractSpokenIsAVersion()
    {
        await Assert.That(LauncherContracts.IsVersion(LauncherContracts.Current)).IsTrue();
    }

    [Test]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": ["2.5"] }""", new[] { "2.5" })]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": ["2.6", "3.0"] }""", new[] { "2.6", "3.0" })]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": [] }""", new string[0])]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64" }""", null)]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": "2.5" }""", null)]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": ["2"] }""", null)]
    [Arguments("""{ "version": "0.3.0", "rid": "linux-arm64", "launcher": [2.5] }""", null)]
    public async Task TheManifestsLauncherIsAListOfMajorMinorOrNone(string manifest, string[]? contracts)
    {
        this.Write("manifest.json", Encoding.UTF8.GetBytes(manifest));

        var layout = BundleLayout.Read(this.Folder);

        if (contracts is null)
        {
            await Assert.That(layout.LauncherContracts).IsNull();
        }
        else
        {
            await Assert.That(layout.LauncherContracts).IsEquivalentTo(contracts);
        }
    }

    [Test]
    [Arguments("")]
    [Arguments("./")]
    public async Task TheManifestIsReadFromTheArchiveAsDownloaded(string prefix)
    {
        var bundle = Bundle(Version);
        bundle["manifest.json"] = Encoding.UTF8.GetBytes("""{ "version": "1.4.0", "rid": "linux-x64", "launcher": ["3.0"] }""");
        var archive = this.Pack(Resign(bundle), prefix);

        var manifest = BundleArchive.ReadManifest(archive);

        await Assert.That(manifest).IsNotNull();
        await Assert.That(manifest!.Version).IsEqualTo("1.4.0");
        await Assert.That(manifest.Rid).IsEqualTo("linux-x64");
        await Assert.That(manifest.LauncherContracts).IsEquivalentTo(["3.0"]);
    }

    [Test]
    public async Task AnArchiveWithoutAManifestHasNone()
    {
        var bundle = Bundle(Version);
        bundle.Remove("manifest.json");

        await Assert.That(BundleArchive.ReadManifest(this.Pack(bundle))).IsNull();
    }

    [Test]
    public async Task WhatIsNotATarGzIsRefused()
    {
        var path = Path.Combine(this.Folder, "not-a-bundle.tar.gz");
        File.WriteAllText(path, "not gzip");

        var refusal = Assert.Throws<BundleException>(() => BundleArchive.ReadManifest(path));

        await Assert.That(refusal.Message).Contains("is not a .tar.gz");
    }

    // the bundle's files as a .tar.gz beside the folder, each entry's name prefixed as some archivers write it
    private string Pack(IReadOnlyDictionary<string, byte[]> files, string prefix = "")
    {
        var path = Path.Combine(this.Folder, "bundle.tar.gz");
        using (var file = File.Create(path))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            foreach (var (name, contents) in files)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, prefix + name) { DataStream = new MemoryStream(contents) });
            }
        }

        return path;
    }
}
