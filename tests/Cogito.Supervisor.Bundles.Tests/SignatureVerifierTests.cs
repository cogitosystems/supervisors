// Adapted from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/tests/Cogito2.Gateway.Setup.Tests/SignatureVerifierTests.cs (feature 0001, ADR-0007): over a real folder in
// place of Setup's staging through its fake host.

using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>
/// Feature 0001, R5: a bundle is accepted only when its <c>SHA256SUMS.sig</c> verifies by a bundle key, and then only
/// when its files match its checksums (cogito2 ADR-0282).
/// </summary>
public sealed class SignatureVerifierTests : BundleFolderTest
{
    private static readonly string Gateway = Path.Combine("gateway", "Cogito2.Gateway.Host");

    [Test]
    public async Task ASignedBundleVerifiesAndSaysWhichKeySignedIt()
    {
        var key = TestBundleKeys.Verifier.Verify(this.Folder);

        await Assert.That(key).IsEqualTo("test-1");
    }

    [Test]
    public async Task AnUnsignedBundleIsRefused()
    {
        File.Delete(Path.Combine(this.Folder, "SHA256SUMS.sig"));

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("The bundle is not signed");
    }

    [Test]
    public async Task ABundleSignedByAnotherKeyIsRefused()
    {
        this.Replace(Resign(Bundle(Version), TestBundleKeys.Stranger));

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("The bundle's signature is not Cogito's");
    }

    [Test]
    public async Task ABundleTamperedWithAndResignedByAnotherKeyIsRefused()
    {
        var bundle = Bundle(Version);
        bundle["gateway/Cogito2.Gateway.Host"] = Encoding.UTF8.GetBytes("someone else's gateway");
        this.Replace(Resign(bundle, TestBundleKeys.Stranger));

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("The bundle's signature is not Cogito's");
    }

    [Test]
    public async Task ABundleWhoseChecksumsWereRewrittenButNotResignedIsRefused()
    {
        var bundle = Bundle(Version);
        bundle["gateway/Cogito2.Gateway.Host"] = Encoding.UTF8.GetBytes("someone else's gateway");
        bundle["SHA256SUMS"] = Sums(bundle);
        this.Replace(bundle);

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("The bundle's signature is not Cogito's");
    }

    [Test]
    public async Task AFileChangedAfterSigningIsRefusedNamingTheFile()
    {
        this.Write("gateway/Cogito2.Gateway.Host", Encoding.UTF8.GetBytes("someone else's gateway"));

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains($"{Gateway} does not match its checksum");
    }

    [Test]
    [Arguments("not a signature")]
    [Arguments("")]
    public async Task AMalformedSignatureIsRefused(string signature)
    {
        this.Write("SHA256SUMS.sig", Encoding.UTF8.GetBytes(signature));

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("The bundle's signature is not Cogito's");
    }

    [Test]
    public async Task ChecksumsThatListTheSignatureAreRefused()
    {
        var bundle = Bundle(Version);
        var listed = Encoding.UTF8.GetString(bundle["SHA256SUMS"])
            + $"{Convert.ToHexStringLower(SHA256.HashData(bundle["SHA256SUMS.sig"]))}  SHA256SUMS.sig\n";
        bundle["SHA256SUMS"] = Encoding.UTF8.GetBytes(listed);
        bundle["SHA256SUMS.sig"] = TestBundleKeys.Sign(bundle["SHA256SUMS"], TestBundleKeys.Trusted);
        this.Replace(bundle);

        var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("lists SHA256SUMS.sig");
    }

    [Test]
    public async Task ARotatedKeyAndTheKeyBeforeItAreBothAccepted()
    {
        var verifier = new SignatureVerifier([TestBundleKeys.Key("bundle-1", TestBundleKeys.Trusted), TestBundleKeys.Key("bundle-2", TestBundleKeys.Rotated)]);

        var first = verifier.Verify(this.Folder);
        this.Replace(Resign(Bundle(Version), TestBundleKeys.Rotated));
        var second = verifier.Verify(this.Folder);

        await Assert.That(first).IsEqualTo("bundle-1");
        await Assert.That(second).IsEqualTo("bundle-2");
    }

    [Test]
    [Arguments("SHA256SUMS")]
    [Arguments("SHA256SUMS.sig")]
    public async Task ChecksumsOrASignatureThatIsALinkIsRefused(string name)
    {
        // a link's target could change between the signature's read and the checksums', so neither may be one; this one
        // points at the very bytes that were there
        var target = Path.Combine(Path.GetTempPath(), "cogito-bundle-target-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(target, File.ReadAllBytes(Path.Combine(this.Folder, name)));
        try
        {
            this.Link(name, target);

            var refusal = Assert.Throws<BundleException>(() => TestBundleKeys.Verifier.Verify(this.Folder));

            await Assert.That(refusal.Message).Contains(name == "SHA256SUMS" ? "is a link" : "The bundle is not signed");
        }
        finally
        {
            File.Delete(target);
        }
    }

    [Test]
    public async Task TheDefaultVerifierTrustsTheReleasedKeysAlone()
    {
        // the tests' key is not a released one: what a supervisor holds is BundleKeys, and that alone
        await Assert.That(BundleKeys.All.Select(key => key.Id)).Contains("bundle-1");

        var refusal = Assert.Throws<BundleException>(() => SignatureVerifier.Default.Verify(this.Folder));

        await Assert.That(refusal.Message).Contains("not Cogito's");
    }

    [Test]
    public async Task EveryReleasedKeyIsAP256PublicKey()
    {
        foreach (var key in BundleKeys.All)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(key.Pem);
            await Assert.That(ecdsa.KeySize).IsEqualTo(256);
            await Assert.That(key.Pem).StartsWith("-----BEGIN PUBLIC KEY-----");
        }

        await Assert.That(BundleKeys.All.Select(key => key.Id).Distinct().Count()).IsEqualTo(BundleKeys.All.Count);
    }
}
