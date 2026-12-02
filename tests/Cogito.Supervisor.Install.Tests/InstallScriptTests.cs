using System.Security.Cryptography;
using Build;

namespace Cogito.Supervisor.Install.Tests;

/// <summary>The installer as the build writes it (feature 0012 R4): the keys and the download host in its markers' place.</summary>
public sealed class InstallScriptTests
{
    [Test]
    public async Task EveryKeyIsWrittenInAndTheMarkersAreGone()
    {
        using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        InstallerKey[] keys = [new("bundle-1", first.ExportSubjectPublicKeyInfoPem()), new("bundle-2", second.ExportSubjectPublicKeyInfoPem())];

        var script = InstallScript.Write(InstallScript.TemplateAt(Repository.Root()), keys, InstallScript.Downloads);

        await Assert.That(script).DoesNotContain(InstallScript.KeysMarker);
        await Assert.That(script).DoesNotContain(InstallScript.DownloadsMarker);
        await Assert.That(script).Contains("DOWNLOADS='https://downloads.cogito2.ai'");
        foreach (var key in keys)
        {
            await Assert.That(script).Contains($"# {key.Id}\n{key.Pem.ReplaceLineEndings("\n")}");
        }

        await Assert.That(script).DoesNotContain("\r");
    }

    [Test]
    public async Task NoKeyIsRefused()
    {
        await Assert.That(() => InstallScript.Write(InstallScript.TemplateAt(Repository.Root()), [], InstallScript.Downloads))
            .Throws<BuildException>().WithMessageContaining("no bundle key");
    }

    [Test]
    public async Task ATemplateWithoutItsMarkersIsRefused()
    {
        await Assert.That(() => InstallScript.Write("#!/bin/sh\n", [new("bundle-1", "pem")], InstallScript.Downloads))
            .Throws<BuildException>().WithMessageContaining(InstallScript.KeysMarker);
    }

    [Test]
    public async Task AValueThatWouldEndItsQuoteIsRefused()
    {
        await Assert.That(() => InstallScript.Write(InstallScript.TemplateAt(Repository.Root()), [new("bundle-1", "pem")], "https://x'; rm -rf /; '"))
            .Throws<BuildException>().WithMessageContaining("quote");
    }
}
