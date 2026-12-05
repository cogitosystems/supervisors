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

    // Feature 0031 R8: a harness's grant is named by its key's scope and its VM's principal, so making it again is the same.
    [Test]
    public async Task AGrantIsNamedTheSameEachTimeAndApartForEachPrincipal()
    {
        var scope = ArmAzureCloud.SecretScope(FakeHarnessKeys.VaultId, "harness-14c7ad234fe94175a9b0d0e6bbde2973");
        var principal = Guid.Parse("11111111-2222-3333-4444-555555555555");

        var name = ArmAzureCloud.AssignmentName(scope, principal);

        await Assert.That(ArmAzureCloud.AssignmentName(ArmAzureCloud.SecretScope(FakeHarnessKeys.VaultId.ToUpperInvariant(), "harness-14c7ad234fe94175a9b0d0e6bbde2973"), principal)).IsEqualTo(name);
        await Assert.That(ArmAzureCloud.AssignmentName(scope, Guid.NewGuid())).IsNotEqualTo(name);
        await Assert.That(ArmAzureCloud.AssignmentName(ArmAzureCloud.SecretScope(FakeHarnessKeys.VaultId, "harness-0f8e3c1d2b4a59687766554433221100"), principal)).IsNotEqualTo(name);
        await Assert.That(name.ToString()[14]).IsEqualTo('5');
    }

    [Test]
    public async Task AKeysScopeIsItsSecretUnderTheVault()
    {
        var scope = ArmAzureCloud.SecretScope(FakeHarnessKeys.VaultId + "/", "harness-14c7ad234fe94175a9b0d0e6bbde2973");

        await Assert.That(scope.ToString()).IsEqualTo($"{FakeHarnessKeys.VaultId}/secrets/harness-14c7ad234fe94175a9b0d0e6bbde2973");
    }
}
