using System.Security.Cryptography;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>The build digest the host report carries (feature 0012 R5, ADR-0018).</summary>
public sealed class HostReportTests
{
    [Test]
    public async Task TheBuildIsTheSha256OfTheRunningExecutable()
    {
        var expected = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Environment.ProcessPath!)));

        await Assert.That(HostReport.Current.Build).IsEqualTo(expected);
    }

    [Test]
    public async Task AFilesDigestIsLowerCaseHex()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "test");

            await Assert.That(HostReport.DigestOf(path)).IsEqualTo("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task NoPathHasNoBuild(string? path)
    {
        await Assert.That(HostReport.DigestOf(path)).IsNull();
    }

    [Test]
    public async Task AnExecutableThatCantBeReadHasNoBuild()
    {
        var missing = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "cogito-supervisor");

        await Assert.That(HostReport.DigestOf(missing)).IsNull();
    }
}
