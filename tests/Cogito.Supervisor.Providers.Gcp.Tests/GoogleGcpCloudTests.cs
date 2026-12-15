namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>
/// A VM's metadata (feature 0080 R2, ADR-0089): Google's Debian images run the bootstrap as the guest agent's startup
/// script, and carry no cloud-init to read user data.
/// </summary>
public sealed class GoogleGcpCloudTests
{
    // Scenario: gcp hands the script to the guest agent
    [Test]
    public async Task TheBootstrapIsTheStartupScriptAndNoUserDataIsSet()
    {
        var script = MachineBootstrap.Render(new WorkBundle("linux-x64", Assignments.Address("1.2.0", "linux-x64"), Assignments.Sha256("1.2.0", "linux-x64")));

        var metadata = GoogleGcpCloud.MetadataOf(new VmRequest(new string('a', 32), "europe-west6", "e2-standard-2", "x64", script))
            .Items.ToDictionary(item => item.Key, item => item.Value);

        await Assert.That(metadata["startup-script"]).IsEqualTo(script);
        await Assert.That(metadata["enable-oslogin"]).IsEqualTo("TRUE");
        await Assert.That(metadata["enable-guest-attributes"]).IsEqualTo("TRUE");
        await Assert.That(metadata.Keys).DoesNotContain("user-data");
        await Assert.That(metadata.Count).IsEqualTo(3);
    }
}
