namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>
/// What of <see cref="ArmAzureCloud"/> runs without Azure: how an RBAC action pattern is read, and the throwaway SSH key.
/// The rest is proven in a real subscription (feature 0009, Procedure A).
/// </summary>
public sealed class ArmAzureCloudTests
{
    [Test]
    [Arguments("*", "Microsoft.Compute/virtualMachines/write", true)]
    [Arguments("Microsoft.Compute/*", "Microsoft.Compute/virtualMachines/write", true)]
    [Arguments("microsoft.compute/virtualmachines/*", "Microsoft.Compute/virtualMachines/runCommands/write", true)]
    [Arguments("Microsoft.Compute/*/read", "Microsoft.Compute/virtualMachines/write", false)]
    [Arguments("Microsoft.Network/*", "Microsoft.Compute/virtualMachines/write", false)]
    public async Task AnActionPatternIsReadAsAzureReadsIt(string pattern, string action, bool matches)
    {
        await Assert.That(ArmAzureCloud.Matches(pattern, action)).IsEqualTo(matches);
    }

    [Test]
    public async Task TheThrowawayKeyIsAnOpenSshRsaPublicKeyMadeAfreshEachTime()
    {
        var key = ArmAzureCloud.ThrowawayKey();

        var parts = key.Split(' ');
        await Assert.That(parts[0]).IsEqualTo("ssh-rsa");
        await Assert.That(parts[1]).StartsWith("AAAAB3NzaC1yc2E");
        await Assert.That(Convert.FromBase64String(parts[1]).Length).IsGreaterThan(384);
        await Assert.That(ArmAzureCloud.ThrowawayKey()).IsNotEqualTo(key);
    }
}
