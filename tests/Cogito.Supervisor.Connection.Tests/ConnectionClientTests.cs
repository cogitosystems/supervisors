using System.Net;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>Wire-level behaviour of <see cref="ConnectionClient"/> against a stub handler.</summary>
public sealed class ConnectionClientTests
{
    private const string NodeId = "node-1";

    private static readonly Connector HarnessDescriptor = Connector.Gateway;

    private static ConnectionClient ClientOver(RecordingHandler handler, Connector? descriptor = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://node.test/") }, descriptor ?? HarnessDescriptor);

    [Test]
    public async Task Enroll_posts_the_token_and_public_key_and_succeeds_on_2xx()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.OK);
        var client = ClientOver(handler);

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var request = handler.Requests.Single();
        await Assert.That(request.Path).IsEqualTo($"/harnesses/{NodeId}/enroll");
        await Assert.That(request.Body).Contains("the-token");
        await Assert.That(request.Body).Contains("the-public-key");
    }

    [Test]
    public async Task EnrollSendsTheProviderTheDescriptorNames()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, new Connector("supervisors", "supervisor-private-key") { Provider = "local" });

        var outcome = await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(EnrollOutcome.Enrolled);
        await Assert.That(handler.Requests.Single().Body).Contains("\"provider\":\"local\"");
    }

    [Test]
    public async Task ANodeThatNamesNoProviderSendsNone()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler);

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(handler.Requests.Single().Body).DoesNotContain("provider");
        await Assert.That(handler.Requests.Single().Body).DoesNotContain("machine_bound");
        await Assert.That(handler.Requests.Single().Body).DoesNotContain("holds_one_harness");
    }

    // ADR-0012: a supervisor reports what its kind means with the kind, false unless its registration says otherwise;
    // whether it holds one harness is no longer one of them (ADR-0029)
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EnrollSendsWhatTheKindMeans(bool machineBound)
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "debug", MachineBound = machineBound });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).Contains($"\"machine_bound\":{(machineBound ? "true" : "false")}");
        await Assert.That(body).DoesNotContain("holds_one_harness");
    }

    // Feature 0031 R1, ADR-0047: a kind that holds its harnesses' keys says so; one that doesn't sends nothing
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EnrollSendsHoldsKeysOnlyWhenTheKindHoldsThem(bool holdsKeys)
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "azure", HoldsKeys = holdsKeys });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        if (holdsKeys)
        {
            await Assert.That(body).Contains("\"holds_keys\":true");
        }
        else
        {
            await Assert.That(body).DoesNotContain("holds_keys");
        }
    }

    // Feature 0024, ADR-0038: the store key's source and what protects the store go with enrolment, from the connector's host
    [Test]
    public async Task EnrollSendsTheKeySourceAndWhatProtectsTheStore()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var host = HostReport.Current with { KeySource = "systemd", KeyProtection = "disk" };
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "local", Host = host });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).Contains("\"key_source\":\"systemd\"");
        await Assert.That(body).Contains("\"key_protection\":\"disk\"");
    }

    [Test]
    public async Task EnrollLeavesOutWhatItDoesNotKnow()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "local", Host = HostReport.Current with { KeySource = "systemd" } });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).Contains("\"key_source\":\"systemd\"");
        await Assert.That(body).DoesNotContain("key_protection");
    }

    // Feature 0079 R2, ADR-0090: where it is deployed goes with enrolment, its keys as written, and is left out when there
    // is none
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EnrollSendsWhereItIsDeployed(bool deployed)
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        IReadOnlyDictionary<string, string>? deployment = deployed
            ? new Dictionary<string, string> { ["project"] = "cogito2-517308", ["region"] = "europe-west6" }
            : null;
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "gcp", Host = HostReport.Current with { Deployment = deployment } });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        if (deployed)
        {
            await Assert.That(body).Contains("\"deployment\":{\"project\":\"cogito2-517308\",\"region\":\"europe-west6\"}");
        }
        else
        {
            await Assert.That(body).DoesNotContain("deployment");
        }
    }

    // Feature 0048, F6, ADR-0067: what the supervisor is called goes with enrolment, and is left out when it has none
    [Test]
    [Arguments("Edge 2")]
    [Arguments(null)]
    public async Task EnrollSendsTheSupervisorsName(string? name)
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "local", Name = name });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        if (name is null)
        {
            await Assert.That(body).DoesNotContain("\"name\"");
        }
        else
        {
            await Assert.That(body).Contains("\"name\":\"Edge 2\"");
        }
    }

    // Feature 0048, F6: the name given wins over the host name, which is used otherwise; both are trimmed and cut to 64
    [Test]
    [Arguments("Edge 2", "pi-kitchen", "Edge 2")]
    [Arguments(null, "pi-kitchen", "pi-kitchen")]
    [Arguments("  ", " pi-kitchen ", "pi-kitchen")]
    [Arguments(null, "", null)]
    [Arguments(null, null, null)]
    public async Task ASupervisorIsNamedAsGivenOrByItsHost(string? given, string? hostName, string? expected) =>
        await Assert.That(Connector.NameOf(given, hostName)).IsEqualTo(expected);

    [Test]
    public async Task ALongHostNameIsCutToSixtyFour()
    {
        var name = Connector.NameOf(null, new string('h', 80));

        await Assert.That(name).IsEqualTo(new string('h', 64));
    }

    // Feature 0048, F9: the plan limit refuses an enrolment, as disabled does, under its own type; feature 0052, F2-F3:
    // so do a kind the plan doesn't offer and a build that isn't official (ADR-0073)
    [Test]
    [Arguments("urn:cogito2:supervisor:plan-limit", Refusal.PlanLimit)]
    [Arguments("urn:cogito2:supervisor:kind-not-offered", Refusal.KindNotOffered)]
    [Arguments("urn:cogito2:supervisor:not-official", Refusal.NotOfficial)]
    public async Task AnEnrollmentRefusedByThePlanSaysWhy(string type, Refusal refusal)
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, type));
        var client = ClientOver(handler);

        var answer = await client.EnrollDetailedAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(answer.Outcome).IsEqualTo(EnrollOutcome.Refused);
        await Assert.That(answer.Refusal).IsEqualTo(refusal);
    }

    // Feature 0052, F1, ADR-0073: a supervisor's enrolment carries its host report, from which the platform judges it
    // Official; what it doesn't know is left out
    [Test]
    public async Task EnrollSendsTheHostReport()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var host = new HostReport("Debian GNU/Linux 13 (trixie)", "x64", "0.3.0", new string('a', 64));
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "local", Host = host });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).Contains("\"os\":\"Debian GNU/Linux 13 (trixie)\"");
        await Assert.That(body).Contains("\"architecture\":\"x64\"");
        await Assert.That(body).Contains("\"version\":\"0.3.0\"");
        await Assert.That(body).Contains($"\"build\":\"{new string('a', 64)}\"");
    }

    [Test]
    public async Task EnrollLeavesOutAVersionItDoesNotKnow()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, Connector.Supervisor with { Provider = "local", Host = new HostReport("Windows 10.0.26300", "arm64", null) });

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).Contains("\"os\":\"Windows 10.0.26300\"");
        await Assert.That(body).Contains("\"architecture\":\"arm64\"");
        await Assert.That(body).DoesNotContain("\"version\"");
    }

    // the gateway names no provider, and its enrolment carries only the token and key
    [Test]
    public async Task TheGatewaysEnrollmentCarriesNoHostReport()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler);

        await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        var body = handler.Requests.Single().Body;
        await Assert.That(body).DoesNotContain("\"os\"");
        await Assert.That(body).DoesNotContain("\"architecture\"");
        await Assert.That(body).DoesNotContain("\"version\"");
    }

    [Test]
    public async Task AnEnrollmentAnsweredForbiddenIsDisabled()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled"));
        var client = ClientOver(handler);

        var outcome = await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(EnrollOutcome.Refused);
    }

    [Test]
    public async Task AnEnrollmentRefusedForItsKindIsWrongKind()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType));
        var client = ClientOver(handler);

        var outcome = await client.EnrollAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(EnrollOutcome.WrongKind);
    }

    // ADR-0339: an environment of a machine-bound kind is one machine, so another supervisor's machine refuses an
    // enrolment as a kind does; the platform's detail says what to do.
    [Test]
    [Arguments(ConnectionClient.MachineTakenProblemType)]
    [Arguments(ConnectionClient.KindProblemType)]
    public async Task AnEnrollmentRefusedForItsMachineIsWrongKindWithThePlatformsDetail(string type)
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Conflict, type, "Add this supervisor to a new environment."));
        var client = ClientOver(handler);

        var answer = await client.EnrollDetailedAsync(NodeId, "the-token", "the-public-key", CancellationToken.None);

        await Assert.That(answer.Outcome).IsEqualTo(EnrollOutcome.WrongKind);
        await Assert.That(answer.Detail).IsEqualTo("Add this supervisor to a new environment.");
    }

    // ADR-0029: a catalogue refused as another supervisor's machine is MachineTaken; feature 0016: one refused for its
    // kind's behaviour (ADR-0012) is WrongKind; both carry the platform's detail. A 409 of a type the supervisor does not
    // know, such as the too-many-harnesses an older platform may still send, or of none, is any other conflict: not
    // enrolled yet.
    [Test]
    [Arguments(ConnectionClient.MachineTakenProblemType, CatalogueOutcome.MachineTaken, "the platform's detail")]
    [Arguments(ConnectionClient.KindProblemType, CatalogueOutcome.WrongKind, "the platform's detail")]
    [Arguments("urn:cogito2:supervisor:too-many-harnesses", CatalogueOutcome.Unreachable, "the platform's detail")]
    public async Task ACatalogueRefusedWithAConflictIsFinalOnlyForItsTypes(string type, CatalogueOutcome outcome, string detail)
    {
        var client = ClientOver(new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Conflict, type, "the platform's detail")), Connector.Supervisor);

        var result = await client.ReportCatalogueAsync(NodeId, new CatalogueBody([]), CancellationToken.None);

        await Assert.That(result.Outcome).IsEqualTo(outcome);
        await Assert.That(result.Detail).IsEqualTo(detail);
    }

    [Test]
    public async Task ACatalogueRefusedForItsKindWithNoDetailIsWrongKindWithNone()
    {
        var client = ClientOver(new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType)), Connector.Supervisor);

        var result = await client.ReportCatalogueAsync(NodeId, new CatalogueBody([]), CancellationToken.None);

        await Assert.That(result.Outcome).IsEqualTo(CatalogueOutcome.WrongKind);
        await Assert.That(result.Detail).IsNull();
    }

    [Test]
    public async Task ACatalogueConflictWithNoProblemTypeIsStillNotEnrolledYet()
    {
        var client = ClientOver(new RecordingHandler(_ => HttpStatusCode.Conflict), Connector.Supervisor);

        var result = await client.ReportCatalogueAsync(NodeId, new CatalogueBody([]), CancellationToken.None);

        await Assert.That(result.Outcome).IsEqualTo(CatalogueOutcome.Unreachable);
    }

    // A conflict that says nothing of kinds is the one it has always been: already enrolled, or racing another call.
    [Test]
    public async Task AnyOtherConflictIsStillARejection()
    {
        var plain = ClientOver(new RecordingHandler(_ => HttpStatusCode.Conflict));
        var another = ClientOver(new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Conflict, "about:blank")));

        await Assert.That(async () => await plain.EnrollAsync(NodeId, "token", "key", CancellationToken.None)).Throws<EnrollmentException>();
        await Assert.That(async () => await another.EnrollAsync(NodeId, "token", "key", CancellationToken.None)).Throws<EnrollmentException>();
    }

    [Test]
    public async Task Paths_are_built_from_the_descriptor_resource_segment()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var client = ClientOver(handler, new Connector("supervisors", "supervisor-private-key"));

        await client.HeartbeatAsync(NodeId, new SignedBeat(DateTimeOffset.UnixEpoch, "sig"), CancellationToken.None);

        await Assert.That(handler.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/heartbeat");
    }

    [Test]
    public async Task Enroll_throws_EnrollmentException_when_the_platform_rejects()
    {
        var handler = new RecordingHandler(_ => HttpStatusCode.Unauthorized);
        var client = ClientOver(handler);

        await Assert.That(async () =>
            await client.EnrollAsync(NodeId, "bad", "key", CancellationToken.None))
            .Throws<EnrollmentException>();
    }

    [Test]
    [Arguments(HttpStatusCode.NoContent, HeartbeatOutcome.Present)]
    [Arguments(HttpStatusCode.Conflict, HeartbeatOutcome.NotEnrolled)]
    [Arguments(HttpStatusCode.NotFound, HeartbeatOutcome.NotFound)]
    [Arguments(HttpStatusCode.Forbidden, HeartbeatOutcome.Refused)]
    [Arguments(HttpStatusCode.Unauthorized, HeartbeatOutcome.Rejected)]
    [Arguments(HttpStatusCode.BadRequest, HeartbeatOutcome.Rejected)]
    public async Task Heartbeat_classifies_the_platform_response(HttpStatusCode status, HeartbeatOutcome expected)
    {
        var client = ClientOver(new RecordingHandler(_ => status));
        var beat = new SignedBeat(DateTimeOffset.UnixEpoch, "sig");

        await Assert.That(await client.HeartbeatAsync(NodeId, beat, CancellationToken.None)).IsEqualTo(expected);
    }

    // A machine whose harness was given a new key is told so, apart from a harness that is disabled (ADR-0260).
    [Test]
    public async Task AForbiddenHeartbeatThatSaysReplacedIsReplaced()
    {
        var replaced = ClientOver(new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, ConnectionClient.ReplacedProblemType)));
        var disabled = ClientOver(new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:harness:disabled")));
        var beat = new SignedBeat(DateTimeOffset.UnixEpoch, "sig");

        await Assert.That(await replaced.HeartbeatAsync(NodeId, beat, CancellationToken.None)).IsEqualTo(HeartbeatOutcome.Refused);
        await Assert.That(await disabled.HeartbeatAsync(NodeId, beat, CancellationToken.None)).IsEqualTo(HeartbeatOutcome.Refused);
    }
}
