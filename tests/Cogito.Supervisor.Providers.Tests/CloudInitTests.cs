namespace Cogito.Supervisor.Providers.Tests;

/// <summary>The shared bootstrap (feature 0010 R8): a provider's steps run first, under the same set -eu.</summary>
public sealed class CloudInitTests
{
    private static readonly WorkBundle Bundle = new("linux-arm64", "https://releases.example/echo-1.2.0-linux-arm64.tar.gz", new string('a', 64));

    [Test]
    public async Task AProvidersStepsRunBeforeTheBundles()
    {
        var script = CloudInit.Render(Bundle, "echo first\r\necho second\n");

        var lines = script.Split('\n');
        await Assert.That(script).DoesNotContain("\r");
        await Assert.That(Array.IndexOf(lines, "set -eu")).IsLessThan(Array.IndexOf(lines, "echo first"));
        await Assert.That(Array.IndexOf(lines, "echo second")).IsLessThan(Array.FindIndex(lines, line => line.StartsWith("url=", StringComparison.Ordinal)));
    }

    // Debian 13's /tmp is tmpfs of half the memory, too small on a 1 GiB machine for the bundle unpacked.
    [Test]
    public async Task TheBundleIsUnpackedOnTheDiskNotInTmp() =>
        await Assert.That(CloudInit.Render(Bundle).Split('\n')).Contains("work=$(mktemp -d -p /var/tmp)");

    [Test]
    public async Task WithoutStepsItIsTheBundlesAlone()
    {
        var script = CloudInit.Render(Bundle);

        await Assert.That(script.Split('\n')[3]).StartsWith("url='https://releases.example/");
    }
}
