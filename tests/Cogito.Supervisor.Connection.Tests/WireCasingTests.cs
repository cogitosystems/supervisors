using System.Text.Json;

namespace Cogito.Supervisor.Connection.Tests;

public sealed class WireCasingTests
{
    [Test]
    public async Task TheEnrollRequestIsSnakeCase()
    {
        var json = JsonSerializer.Serialize(new EnrollRequest("token", "key"), ConnectionJsonContext.Default.EnrollRequest);

        var withProvider = JsonSerializer.Serialize(new EnrollRequest("token", "key", "local"), ConnectionJsonContext.Default.EnrollRequest);

        // a node that reports no provider, as the harness, sends none
        await Assert.That(Names(json)).IsEquivalentTo(["enrollment_token", "public_key"]);
        await Assert.That(Names(withProvider)).IsEquivalentTo(["enrollment_token", "public_key", "provider"]);
    }

    [Test]
    public async Task TheSignedBeatIsSnakeCase()
    {
        var json = JsonSerializer.Serialize(new SignedBeat(DateTimeOffset.UnixEpoch, "signature"), ConnectionJsonContext.Default.SignedBeat);

        await Assert.That(Names(json)).IsEquivalentTo(["timestamp_utc", "signature"]);
    }

    [Test]
    public async Task AHeartbeatCarriesItsHostInSnakeCase()
    {
        var beat = new SignedBeat(DateTimeOffset.UnixEpoch, "signature", "Debian GNU/Linux 13 (trixie)", "x64", "0.1.0", new string('a', 64));
        var json = JsonSerializer.Serialize(beat, ConnectionJsonContext.Default.SignedBeat);

        await Assert.That(Names(json)).IsEquivalentTo(["timestamp_utc", "signature", "os", "architecture", "version", "build"]);
    }

    [Test]
    public async Task TheStoresProtectionIsSnakeCase()
    {
        var beat = new SignedBeat(DateTimeOffset.UnixEpoch, "signature", KeySource: "systemd", KeyProtection: "disk");
        var enrolment = new EnrollRequest("token", "key", "local", KeySource: "systemd", KeyProtection: "disk");

        await Assert.That(Names(JsonSerializer.Serialize(beat, ConnectionJsonContext.Default.SignedBeat)))
            .IsEquivalentTo(["timestamp_utc", "signature", "key_source", "key_protection"]);
        await Assert.That(Names(JsonSerializer.Serialize(enrolment, ConnectionJsonContext.Default.EnrollRequest)))
            .IsEquivalentTo(["enrollment_token", "public_key", "provider", "key_source", "key_protection"]);
    }

    // Feature 0052, F1: the host report at enrolment has the heartbeat's names (protocol 1.10)
    [Test]
    public async Task AnEnrolmentCarriesItsHostInSnakeCase()
    {
        var enrolment = new EnrollRequest("token", "key", "local", Os: "Debian GNU/Linux 13 (trixie)", Architecture: "x64", Version: "0.3.0");

        await Assert.That(Names(JsonSerializer.Serialize(enrolment, ConnectionJsonContext.Default.EnrollRequest)))
            .IsEquivalentTo(["enrollment_token", "public_key", "provider", "os", "architecture", "version"]);
    }

    // Feature 0079 R2, ADR-0090: `deployment` is snake case, and its keys are as written, no naming policy applied
    [Test]
    public async Task TheDeploymentsKeysAreAsWritten()
    {
        var deployment = new Dictionary<string, string> { ["resource_group"] = "supervisor", ["harness_group"] = "harnesses" };
        var beat = new SignedBeat(DateTimeOffset.UnixEpoch, "signature", Deployment: deployment);
        var enrolment = new EnrollRequest("token", "key", "azure", Deployment: deployment);

        foreach (var json in new[]
                 {
                     JsonSerializer.Serialize(beat, ConnectionJsonContext.Default.SignedBeat),
                     JsonSerializer.Serialize(enrolment, ConnectionJsonContext.Default.EnrollRequest),
                 })
        {
            using var document = JsonDocument.Parse(json);
            var keys = document.RootElement.GetProperty("deployment").EnumerateObject().Select(property => property.Name).ToArray();
            await Assert.That(keys).IsEquivalentTo(["resource_group", "harness_group"]);
        }
    }

    [Test]
    public async Task ThisMachineIsDescribed()
    {
        var host = HostReport.Current;

        await Assert.That(host.Os).IsNotEmpty();
        await Assert.That(host.Architecture).IsNotEmpty();
        await Assert.That(host.Version ?? string.Empty).DoesNotContain("+");
    }

    private static string[] Names(string json)
    {
        using var document = JsonDocument.Parse(json);

        return document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
    }
}
