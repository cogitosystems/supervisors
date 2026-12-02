// Adapted from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/tests/Cogito2.Gateway.Setup.Tests/ChecksumsTests.cs (feature 0001, ADR-0007).

using System.Text;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>
/// A bundle's <c>SHA256SUMS</c>, over a real folder: every listed file matches, and there is no file it does not list.
/// </summary>
public sealed class ChecksumsTests : BundleFolderTest
{
    [Test]
    public async Task ABundleAsItWasBuiltVerifies()
    {
        Checksums.Verify(this.Folder);

        await Assert.That(Checksums.Read(this.Folder).Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(
            ["gateway/Cogito2.Gateway.Host", "gateway/appsettings.json", "manifest.json", "setup/Cogito2.Gateway.Setup"]);
        await Assert.That(BundleFiles.List(this.Folder)).IsEquivalentTo(
            ["SHA256SUMS", "SHA256SUMS.sig", "gateway/Cogito2.Gateway.Host", "gateway/appsettings.json", "manifest.json", "setup/Cogito2.Gateway.Setup"]);
    }

    [Test]
    public async Task AChangedFileIsRefusedAndNamed()
    {
        this.Write("gateway/Cogito2.Gateway.Host", [1, 2, 3]);

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("Cogito2.Gateway.Host does not match its checksum");
    }

    [Test]
    public async Task AMissingFileIsRefusedAndNamed()
    {
        File.Delete(Path.Combine(this.Folder, "manifest.json"));

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("manifest.json is missing");
    }

    [Test]
    public async Task AnUnlistedFileIsRefusedAndNamed()
    {
        this.Write("setup/also-run-me.sh", [1]);

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("also-run-me.sh is not listed in SHA256SUMS");
    }

    [Test]
    public async Task AFolderWithoutChecksumsIsNotABundle()
    {
        File.Delete(Path.Combine(this.Folder, "SHA256SUMS"));

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("it has no SHA256SUMS");
    }

    [Test]
    [Arguments("not a checksum")]
    [Arguments("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  ../outside")]
    [Arguments("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  /etc/passwd")]
    [Arguments("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  gateway\\..\\..\\outside")]
    [Arguments("zzb0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  manifest.json")]
    public async Task AListThatIsNotOneOrNamesAFileOutsideIsRefused(string line)
    {
        this.Write("SHA256SUMS", Encoding.UTF8.GetBytes(line + "\n"));

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("is not a list of checksums");
    }

    [Test]
    public async Task TheSignatureIsTheOneOtherFileNotListed()
    {
        // what Checksums exempts, besides itself: a stray file of that name elsewhere is still an unlisted file
        this.Write("gateway/SHA256SUMS.sig", [1]);

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains(Path.Combine("gateway", "SHA256SUMS.sig") + " is not listed in SHA256SUMS");
    }

    [Test]
    [Arguments("SHA256SUMS.sig")]
    [Arguments("SHA256SUMS")]
    public async Task ChecksumsThatListThemselvesOrTheSignatureAreRefused(string name)
    {
        this.Write("SHA256SUMS", Encoding.UTF8.GetBytes($"e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  {name}\n"));

        var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains($"lists {name}");
    }

    [Test]
    public async Task TheBinaryMarkerAndALeadingDotSlashAreRead()
    {
        this.Write("SHA256SUMS", Encoding.UTF8.GetBytes("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855 *./gateway/empty\r\n"));

        var sums = Checksums.Read(this.Folder);

        await Assert.That(sums["gateway/empty"]).IsEqualTo("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    }

    [Test]
    public async Task AListedFileThatIsALinkIsRefusedAndNamed()
    {
        // the link points at the very bytes listed, so only its being a link refuses it
        var target = Path.Combine(Path.GetTempPath(), "cogito-bundle-target-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(target, File.ReadAllBytes(Path.Combine(this.Folder, "gateway", "appsettings.json")));
        try
        {
            this.Link(Path.Combine("gateway", "appsettings.json"), target);

            var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

            await Assert.That(refusal.Message).Contains(Path.Combine("gateway", "appsettings.json") + " is a link");
        }
        finally
        {
            File.Delete(target);
        }
    }

    [Test]
    public async Task AnUnlistedLinkToAFolderIsListedAndRefused()
    {
        var target = Directory.CreateTempSubdirectory("cogito-bundle-target-").FullName;
        try
        {
            this.Link("elsewhere", target);

            var refusal = Assert.Throws<BundleException>(() => Checksums.Verify(this.Folder));

            await Assert.That(refusal.Message).Contains("elsewhere is not listed in SHA256SUMS");
        }
        finally
        {
            Directory.Delete(target);
        }
    }
}
