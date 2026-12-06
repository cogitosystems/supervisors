namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>What of SdkAwsCloud is checked here without AWS: the rest is Procedure A's.</summary>
public sealed class SdkAwsCloudTests
{
    // aws-permissions simulates the role, not the task's session.
    [Test]
    [Arguments("arn:aws:sts::123456789012:assumed-role/sv-test-supervisor/a1b2c3", "arn:aws:iam::123456789012:role/sv-test-supervisor")]
    [Arguments("arn:aws-cn:sts::123456789012:assumed-role/role/session", "arn:aws-cn:iam::123456789012:role/role")]
    [Arguments("arn:aws:iam::123456789012:user/developer", "arn:aws:iam::123456789012:user/developer")]
    public async Task ASessionIsSimulatedAsItsRole(string caller, string role) =>
        await Assert.That(SdkAwsCloud.RoleOf(caller)).IsEqualTo(role);

    [Test]
    public async Task DebiansParameterNamesItsCurrentAmi() =>
        await Assert.That(SdkAwsCloud.DebianParameter("arm64")).IsEqualTo("/aws/service/debian/release/13/latest/arm64");
}
