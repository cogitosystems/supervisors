namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>Feature 0040, R2: the resident's versions ordered by SemVer 2.0.0's precedence.</summary>
public sealed class SemVerTests
{
    [Test]
    [Arguments("1.0.0", "1.0.1")]
    [Arguments("1.9.0", "1.10.0")]
    [Arguments("1.0.0-alpha", "1.0.0")]
    [Arguments("1.0.0-alpha", "1.0.0-alpha.1")]
    [Arguments("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [Arguments("1.0.0-alpha.beta", "1.0.0-beta")]
    [Arguments("1.0.0-beta.2", "1.0.0-beta.11")]
    [Arguments("1.0.0-rc.1", "1.0.0")]
    [Arguments("99999999999999999999999.0.0", "100000000000000000000000.0.0")]
    public async Task TheFirstPrecedesTheSecond(string lower, string higher)
    {
        await Assert.That(SemVer.Compare(lower, higher)).IsEqualTo(-1);
        await Assert.That(SemVer.Compare(higher, lower)).IsEqualTo(1);
    }

    [Test]
    public async Task BuildMetadataIsIgnored()
    {
        await Assert.That(SemVer.Compare("1.2.0+abc", "1.2.0+def")).IsEqualTo(0);
    }

    [Test]
    [Arguments("1.2", "1.2.0")]
    [Arguments("latest", "1.2.0")]
    public async Task WhatIsNotAVersionIsNotOrdered(string left, string right)
    {
        await Assert.That(SemVer.Compare(left, right)).IsNull();
    }
}
