using System.Security.Cryptography;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>Enrolment, presence, the store key and what the supervisor declares (enrolment-and-presence.md, store-key.md).</summary>
[RunOn(OS.Linux)]
public sealed class EnrolmentTests : EndToEndTest
{
    [Test]
    public async Task ItEnrolsAndIsPresent()
    {
        this.Start();

        await this.EventuallyAsync(() => this.SupervisorSent("heartbeat").Count(beat => beat.Taken) >= 2, "two heartbeats from the supervisor");

        var enrolment = this.SupervisorSent("enroll").Single(enrolment => enrolment.Taken).Body!.Value;
        await Assert.That(enrolment.GetProperty("provider").GetString()).IsEqualTo("echo-test");
        await Assert.That(enrolment.GetProperty("machine_bound").GetBoolean()).IsFalse();
        await Assert.That(enrolment.TryGetProperty("holds_one_harness", out _)).IsFalse();

        // a kind that holds no keys doesn't say so (protocol 1.7, ADR-0047)
        await Assert.That(enrolment.TryGetProperty("holds_keys", out _)).IsFalse();
        await Assert.That(enrolment.GetProperty("public_key").GetString()).IsEqualTo(this.Platform.Supervisor.Enrolled);

        // the build digest of the executable it runs as, at enrolment and in the beat carrying its host (ADR-0018); every
        // body the stand-in took was valid against its schema
        var build = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(SupervisorRun.Executable)));
        await Assert.That(enrolment.GetProperty("build").GetString()).IsEqualTo(build);
        var host = this.SupervisorSent("heartbeat").First(beat => beat.Taken && beat.Body!.Value.TryGetProperty("os", out _)).Body!.Value;
        await Assert.That(host.GetProperty("build").GetString()).IsEqualTo(build);

        // its store key's source and what protects the store, as the suite's key source gives them (feature 0024, ADR-0038)
        await Assert.That(enrolment.GetProperty("key_source").GetString()).IsEqualTo("cogito2");
        await Assert.That(enrolment.GetProperty("key_protection").GetString()).IsEqualTo("platform");
        await Assert.That(host.GetProperty("key_source").GetString()).IsEqualTo("cogito2");
        await Assert.That(host.GetProperty("key_protection").GetString()).IsEqualTo("platform");

        // the rest of its host report goes with enrolment too, as the beat carries it, so the platform can judge it
        // Official before it beats (feature 0052, F1, ADR-0073)
        foreach (var property in new[] { "os", "architecture", "version" })
        {
            await Assert.That(enrolment.GetProperty(property).GetString()).IsEqualTo(host.GetProperty(property).GetString());
        }
    }

    // Feature 0048, F6: it enrols under the name it is given, and its host name otherwise (ADR-0067)
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ItEnrolsUnderItsName(bool named)
    {
        this.Start(withKey: true, more: named ? ["--name", "Edge 2"] : []);

        await this.EventuallyAsync(() => this.SupervisorSent("enroll").Any(enrolment => enrolment.Taken), "the supervisor's enrolment");

        var enrolment = this.SupervisorSent("enroll").Single(enrolment => enrolment.Taken).Body!.Value;
        await Assert.That(enrolment.GetProperty("name").GetString()).IsEqualTo(named ? "Edge 2" : System.Environment.MachineName);
    }

    // Feature 0079 R1, R2 (ADR-0090): where it is deployed, as its template sets it in its environment, goes with enrolment
    // and the beat carrying its host; a key that breaks the protocol's rules is left out, and the rest still go
    [Test]
    public async Task ItReportsWhereItIsDeployed()
    {
        this.VariantEnvironment["Deployment__stack"] = "prod-supervisor";
        this.VariantEnvironment["Deployment__region"] = " eu-central-1 ";
        this.VariantEnvironment["Deployment__settings_parameter"] = "/" + new string('p', 299);
        this.Start();

        await this.EventuallyAsync(
            () => this.SupervisorSent("heartbeat").Any(beat => beat.Taken && beat.Body!.Value.TryGetProperty("os", out _)),
            "the supervisor's heartbeat with its host");

        var enrolment = this.SupervisorSent("enroll").Single(enrolment => enrolment.Taken).Body!.Value;
        var host = this.SupervisorSent("heartbeat").First(beat => beat.Taken && beat.Body!.Value.TryGetProperty("os", out _)).Body!.Value;
        foreach (var body in new[] { enrolment, host })
        {
            var deployment = body.GetProperty("deployment");
            await Assert.That(deployment.EnumerateObject().Select(key => key.Name)).IsEquivalentTo(["region", "stack"]);
            await Assert.That(deployment.GetProperty("stack").GetString()).IsEqualTo("prod-supervisor");
            await Assert.That(deployment.GetProperty("region").GetString()).IsEqualTo("eu-central-1");
        }
    }

    [Test]
    public async Task ItDeclaresItself()
    {
        this.Start();

        await this.EventuallyAsync(
            () => this.SupervisorSent("catalogue").Any(catalogue => catalogue.Taken) && this.SupervisorSent("preflight").Any(preflight => preflight.Taken),
            "the supervisor's catalogue and preflight");

        var catalogue = this.SupervisorSent("catalogue").First(catalogue => catalogue.Taken).Body!.Value;
        var environment = catalogue.GetProperty("environments").EnumerateArray().Single();
        // named by its location, derived as the protocol says (feature 0048, ADR-0065), and no longer by a key
        await Assert.That(environment.GetProperty("location").GetString()).IsEqualTo(StandIn.StandInPlatform.Location);
        await Assert.That(environment.TryGetProperty("key", out _)).IsFalse();
        var size = environment.GetProperty("sizes").EnumerateArray().Single();
        await Assert.That(size.GetProperty("key").GetString()).IsEqualTo("echo");
        await Assert.That(size.GetProperty("default").GetBoolean()).IsTrue();

        var preflight = this.SupervisorSent("preflight").First(preflight => preflight.Taken).Body!.Value;
        var check = preflight.GetProperty("checks").EnumerateArray().Single(check => check.GetProperty("name").GetString() == "harnesses-folder");
        await Assert.That(check.GetProperty("status").GetString()).IsEqualTo("passed").Because(check.GetRawText());
    }

    [Test]
    public async Task ItsStoreKeyIsReleasedAtEveryStart()
    {
        var first = this.Start();
        await this.BeatsAsync(DateTimeOffset.MinValue);
        var enrolled = this.Platform.Supervisor.Enrolled;
        await Assert.That(await first.StopAsync()).IsEqualTo(0).Because(first.Said());

        var since = DateTimeOffset.UtcNow;
        this.Start(withKey: false);

        await this.BeatsAsync(since);
        await Assert.That(this.SupervisorSent("storekey").Count(release => release.Taken && release.At > since)).IsEqualTo(1);
        await Assert.That(this.SupervisorSent("enroll").Count(enrolment => enrolment.Taken)).IsEqualTo(1);
        await Assert.That(this.Platform.Supervisor.Enrolled).IsEqualTo(enrolled);
    }
}
