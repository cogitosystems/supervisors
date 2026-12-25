using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Providers;
using Cogito.Supervisor.Providers.Local;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>
/// The schemas (feature 0002 R2, R4): every sample is valid; every body the client sends, built as the client builds it,
/// is valid; and what a schema does not name is allowed, and ignored by the client (ADR-0011).
/// </summary>
public sealed class SchemaTests
{
    private const string NodeId = "0f8e7d6c5b4a49388271605f4e3d2c1b";

    private const string Harness = "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d";

    // the machines of the work-assignments sample: the assignments', and the one its machine work provisions
    private const string Machine = "3f8e7d6c5b4a49388271605f4e3d2c1b";

    private const string Provisioned = "7a6b5c4d3e2f41a09b8c7d6e5f4a3b2c";

    /// <summary>The bodies a supervisor sends and reads, one schema each (R2).</summary>
    private static readonly string[] Bodies =
    [
        "catalogue", "connection-key-request", "enroll-request", "gateway-status", "install-key", "logs-answer", "logs-asks",
        "machine-logs", "machine-report", "machine-status", "machine-work-report", "preflight-report", "problem",
        "release-request", "release-response", "signed-beat", "step", "work-assignments", "work-report",
    ];

    public static IEnumerable<string> SchemaNames() => Protocol.SchemaNames();

    [Test]
    public async Task EveryBodyHasASchemaAndASample()
    {
        await Assert.That(Protocol.SchemaNames()).IsEquivalentTo(Bodies);
        await Assert.That(Bodies.Where(name => !Protocol.HasSample(name))).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(SchemaNames))]
    public async Task ItsSampleValidates(string name)
    {
        await Assert.That(Protocol.Errors(name, Protocol.Sample(name))).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(SchemaNames))]
    public async Task APropertyItDoesNotNameIsAllowed(string name)
    {
        var sample = JsonNode.Parse(Protocol.Sample(name))!.AsObject();
        sample["added_in_a_later_minor_version"] = new JsonObject { ["anything"] = 1 };

        await Assert.That(Protocol.Errors(name, sample.ToJsonString())).IsEmpty();
    }

    [Test]
    public async Task ABodyWithoutARequiredPropertyFailsNamingIt()
    {
        var report = JsonNode.Parse(JsonSerializer.Serialize(new WorkReport(3, WorkPhases.Started), ConnectionJsonContext.Default.WorkReport))!.AsObject();
        report.Remove("phase");

        var errors = Protocol.Errors("work-report", report.ToJsonString());

        await Assert.That(errors).IsNotEmpty();
        await Assert.That(string.Join("\n", errors)).Contains("phase");
    }

    [Test]
    public async Task LocalEnrolsWithWhatItsKindMeans()
    {
        var platform = new Capturing();

        await platform.Client(LocalRegistration.Instance.Connector).EnrollAsync(NodeId, "the-token", Identity().PublicKeySpki, CancellationToken.None);

        await Assert.That(Protocol.Errors("enroll-request", platform.Body)).IsEmpty();
        using var body = JsonDocument.Parse(platform.Body);
        await Assert.That(body.RootElement.GetProperty("provider").GetString()).IsEqualTo("local");
        await Assert.That(body.RootElement.GetProperty("machine_bound").GetBoolean()).IsTrue();
        await Assert.That(body.RootElement.TryGetProperty("holds_one_harness", out _)).IsFalse();
        await Assert.That(body.RootElement.GetProperty("build").GetString()).IsEqualTo(HostReport.Current.Build);
    }

    [Test]
    public async Task ARegistrationThatSaysNothingEnrolsAsNeither()
    {
        var platform = new Capturing();

        await platform.Client(new Silent().Connector).EnrollAsync(NodeId, "the-token", Identity().PublicKeySpki, CancellationToken.None);

        await Assert.That(Protocol.Errors("enroll-request", platform.Body)).IsEmpty();
        using var body = JsonDocument.Parse(platform.Body);
        await Assert.That(body.RootElement.GetProperty("provider").GetString()).IsEqualTo("silent");
        await Assert.That(body.RootElement.GetProperty("machine_bound").GetBoolean()).IsFalse();
        await Assert.That(body.RootElement.TryGetProperty("holds_one_harness", out _)).IsFalse();
    }

    [Test]
    public async Task HeartbeatAndGoodbyeAreSignedBeats()
    {
        var platform = new Capturing();
        var client = platform.Client(LocalRegistration.Instance.Connector);
        using var identity = Identity();
        var now = DateTimeOffset.UtcNow;
        var host = HostReport.Current;

        // as the heartbeat service builds them: the host on a heartbeat, none on goodbye
        await client.HeartbeatAsync(NodeId, new SignedBeat(now, identity.Sign(NodeId, now), host.Os, host.Architecture, host.Version, host.Build), CancellationToken.None);
        await client.GoodbyeAsync(NodeId, new SignedBeat(now, identity.Sign(NodeId, now)), CancellationToken.None);

        await Assert.That(platform.Requests.Select(request => request.Path)).IsEquivalentTo([$"/supervisors/{NodeId}/heartbeat", $"/supervisors/{NodeId}/goodbye"]);
        foreach (var request in platform.Requests)
        {
            await Assert.That(Protocol.Errors("signed-beat", request.Body)).IsEmpty();
        }
    }

    // Feature 0024, ADR-0038 (1.4): the store key's source and what protects the store, on enrolment and the host report
    [Test]
    public async Task TheStoresProtectionGoesWithEnrolmentAndTheHost()
    {
        var platform = new Capturing();
        var host = HostReport.Current with { KeySource = "systemd", KeyProtection = "disk" };
        var client = platform.Client(LocalRegistration.Instance.Connector with { Host = host });
        using var identity = Identity();
        var now = DateTimeOffset.UtcNow;

        await client.EnrollAsync(NodeId, "the-token", identity.PublicKeySpki, CancellationToken.None);
        await client.HeartbeatAsync(
            NodeId,
            new SignedBeat(now, identity.Sign(NodeId, now), host.Os, host.Architecture, host.Version, host.Build, host.KeySource, host.KeyProtection),
            CancellationToken.None);

        await Assert.That(Protocol.Errors("enroll-request", platform.Requests[0].Body)).IsEmpty();
        await Assert.That(Protocol.Errors("signed-beat", platform.Requests[1].Body)).IsEmpty();
        foreach (var request in platform.Requests)
        {
            using var body = JsonDocument.Parse(request.Body);
            await Assert.That(body.RootElement.GetProperty("key_source").GetString()).IsEqualTo("systemd");
            await Assert.That(body.RootElement.GetProperty("key_protection").GetString()).IsEqualTo("disk");
        }
    }

    // Feature 0079 R7, ADR-0090 (1.13): where it is deployed, on enrolment and the host report
    [Test]
    public async Task TheDeploymentGoesWithEnrolmentAndTheHost()
    {
        var platform = new Capturing();
        var deployment = new Dictionary<string, string> { ["stack"] = "prod-supervisor", ["region"] = "eu-central-1", ["settings_parameter"] = "/cogito/settings" };
        var host = HostReport.Current with { Deployment = deployment };
        var client = platform.Client(LocalRegistration.Instance.Connector with { Host = host });
        using var identity = Identity();
        var now = DateTimeOffset.UtcNow;

        await client.EnrollAsync(NodeId, "the-token", identity.PublicKeySpki, CancellationToken.None);
        await client.HeartbeatAsync(NodeId, new SignedBeat(now, identity.Sign(NodeId, now), host.Os, host.Architecture, host.Version, host.Build, Deployment: host.Deployment), CancellationToken.None);

        await Assert.That(Protocol.Errors("enroll-request", platform.Requests[0].Body)).IsEmpty();
        await Assert.That(Protocol.Errors("signed-beat", platform.Requests[1].Body)).IsEmpty();
        foreach (var request in platform.Requests)
        {
            using var body = JsonDocument.Parse(request.Body);
            await Assert.That(body.RootElement.GetProperty("deployment").GetProperty("settings_parameter").GetString()).IsEqualTo("/cogito/settings");
        }
    }

    // Feature 0079 R7: what the platform drops whole (cogito2 ADR-0609) is invalid
    [Test]
    [Arguments("enroll-request")]
    [Arguments("signed-beat")]
    public async Task ADeploymentThatBreaksARuleIsInvalid(string name)
    {
        JsonObject[] invalid =
        [
            new() { ["Stack"] = "prod-supervisor" },
            new() { ["store-name"] = "eu1" },
            new() { [new string('k', 33)] = "x" },
            new() { ["stack"] = "" },
            new() { ["stack"] = new string('s', 257) },
            new() { ["stack"] = 1 },
            new() { ["region"] = new JsonObject { ["primary"] = "eu-central-1" } },
            new(Enumerable.Range(1, 17).Select(index => KeyValuePair.Create($"key{index}", (JsonNode?)"value"))),
        ];

        foreach (var deployment in invalid)
        {
            var sample = JsonNode.Parse(Protocol.Sample(name))!.AsObject();
            sample["deployment"] = deployment;

            await Assert.That(string.Join("\n", Protocol.Errors(name, sample.ToJsonString()))).Contains("deployment").Because(deployment.ToJsonString());
        }
    }

    [Test]
    [Arguments("enroll-request")]
    [Arguments("signed-beat")]
    public async Task ADeploymentAtEveryLimitIsValid(string name)
    {
        var sample = JsonNode.Parse(Protocol.Sample(name))!.AsObject();
        var deployment = new JsonObject(Enumerable.Range(1, 15).Select(index => KeyValuePair.Create($"key_{index}", (JsonNode?)"v")))
        {
            [new string('k', 32)] = new string('v', 256),
        };
        sample["deployment"] = deployment;

        await Assert.That(Protocol.Errors(name, sample.ToJsonString())).IsEmpty();
    }

    [Test]
    [Arguments("enroll-request")]
    [Arguments("signed-beat")]
    public async Task AKeySourceIsASlugAndAProtectionAnyString(string name)
    {
        var sample = JsonNode.Parse(Protocol.Sample(name))!.AsObject();

        // a protection a later minor version adds is not a schema violation: a reader treats it as absent
        sample["key_protection"] = "enclave";
        await Assert.That(Protocol.Errors(name, sample.ToJsonString())).IsEmpty();

        sample["key_source"] = "Systemd";
        await Assert.That(string.Join("\n", Protocol.Errors(name, sample.ToJsonString()))).Contains("key_source");
    }

    [Test]
    public async Task TheStoreKeyRequestIsValid()
    {
        var platform = new Capturing(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        await platform.Client(LocalRegistration.Instance.Connector).ReleaseStoreKeyAsync(NodeId, CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/storekey");
        await Assert.That(Protocol.Errors("release-request", platform.Body)).IsEmpty();
    }

    [Test]
    public async Task TheConnectionKeyRequestIsValid()
    {
        var platform = new Capturing(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        await platform.Client(LocalRegistration.Instance.Connector).ReleaseConnectionKeyAsync(NodeId, Harness, 3, CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/work/{Harness}/key");
        await Assert.That(Protocol.Errors("connection-key-request", platform.Body)).IsEmpty();
    }

    [Test]
    [Arguments(WorkPhases.Provisioning, "Downloading 1.4.0.", null, null)]
    [Arguments(WorkPhases.Started, "The gateway is started at version 1.4.0.", "machine-1", "done")]
    [Arguments(WorkPhases.Failed, "Setup's install exited with code 2.", null, "failed")]
    public async Task AWorkReportIsValid(string phase, string? message, string? reference, string? outcome)
    {
        var platform = new Capturing();

        // as the work reporter builds it
        await platform.Client(LocalRegistration.Instance.Connector).ReportWorkAsync(NodeId, Harness, new WorkReport(3, phase, message, reference, outcome), CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/work/{Harness}/report");
        await Assert.That(Protocol.Errors("work-report", platform.Body)).IsEmpty();
    }

    // Feature 0029, R7; feature 0061, R1: the machine work report as the machine work reporter builds it, naming its
    // machine by id, in every phase, the lifecycle's too
    [Test]
    [Arguments(MachinePhases.Provisioning, "Making machine-3f8e, Standard_B2s in westeurope, with a vTPM.", null)]
    [Arguments(MachinePhases.Starting, "Starting machine-3f8e.", null)]
    [Arguments(MachinePhases.Running, "Updating the machine's packages.", null)]
    [Arguments(MachinePhases.Stopping, "Deallocating machine-3f8e.", null)]
    [Arguments(MachinePhases.Rebooting, "Restarting machine-3f8e through Azure.", null)]
    [Arguments(MachinePhases.Removing, "Deleting machine-3f8e, with its disk, network interface and address.", null)]
    [Arguments(MachinePhases.Done, null, "done")]
    [Arguments(MachinePhases.Failed, "Setup refused machine-update (error: podman 4.9.3 is below 5.0.)", "failed")]
    public async Task AMachineWorkReportIsValid(string phase, string? message, string? outcome)
    {
        var platform = new Capturing();

        await platform.Client(LocalRegistration.Instance.Connector).ReportMachineWorkAsync(
            NodeId, new MachineWorkReport(Machine, 2, phase, message, outcome), CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/machines/work/report");
        await Assert.That(Protocol.Errors("machine-work-report", platform.Body)).IsEmpty();
    }

    // protocol 1.12: a machine is named by its id; location and harness no longer name one
    [Test]
    public async Task AMachineWorkReportNamingNoMachineByItsIdIsInvalid()
    {
        await Assert.That(Protocol.Errors("machine-work-report", """{"location":"c93af13b7a01449a86dbfab4b3f7b0ec","epoch":2,"phase":"running"}""")).IsNotEmpty();
        await Assert.That(Protocol.Errors("machine-work-report", """{"machine":"machine-1","epoch":2,"phase":"running"}""")).IsNotEmpty();
        await Assert.That(Protocol.Errors("machine-work-report", """{"epoch":2,"phase":"running"}""")).IsNotEmpty();
    }

    // protocol 1.12: an assignment names its machine; work naming none, or a held machine without its location, is invalid
    [Test]
    public async Task WorkWithoutItsMachinesIsInvalid()
    {
        var work = JsonNode.Parse(Protocol.Sample("work-assignments"))!.AsObject();
        work["assignments"]![0]!.AsObject().Remove("machine");
        await Assert.That(string.Join("\n", Protocol.Errors("work-assignments", work.ToJsonString()))).Contains("machine");

        work = JsonNode.Parse(Protocol.Sample("work-assignments"))!.AsObject();
        work["held"]![0]!.AsObject().Remove("location");
        await Assert.That(Protocol.Errors("work-assignments", work.ToJsonString())).IsNotEmpty();

        work = JsonNode.Parse(Protocol.Sample("work-assignments"))!.AsObject();
        work["machines"]![0]!["action"] = "configure";
        await Assert.That(Protocol.Errors("work-assignments", work.ToJsonString())).IsNotEmpty();
    }

    // Feature 0087 R1 (protocol 1.14): a step as the step sender sends it, a program's and a cloud call's
    [Test]
    [Arguments("program", "cogito-gateway-setup install", "--bundle /tmp/b --key - --harness a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d", "failed", 1, "E: Unable to locate package podman\n", true)]
    [Arguments("script", "azure bootstrap wait", null, "timed_out", null, "waiting\n", false)]
    [Arguments("cloud", "azure make", "machine-3f8e Standard_B2s westeurope", "done", null, null, false)]
    public async Task AStepIsValid(string kind, string name, string? arguments, string outcome, int? exitCode, string? output, bool cut)
    {
        var platform = new Capturing();
        var at = DateTimeOffset.Parse("2026-12-23T14:02:11Z", System.Globalization.CultureInfo.InvariantCulture);

        await platform.Client(LocalRegistration.Instance.Connector).SendStepAsync(
            NodeId, new Step("harness", Harness, 3, 1, kind, name, arguments, at, at.AddSeconds(89), outcome, exitCode, output, cut), CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/steps");
        await Assert.That(Protocol.Errors("step", platform.Body)).IsEmpty();
    }

    // Feature 0088 R1, R2 (protocol 1.15, launcher 2.8): an ask's scope is open, so a later one still parses; an answer's
    // outcome and an entry's log are not
    [Test]
    public async Task AnAskOfAScopeNotYetKnownIsValid()
    {
        var asks = JsonNode.Parse(Protocol.Sample("logs-asks"))!.AsObject();
        asks["asks"]![0]!["scope"] = "cluster";

        await Assert.That(Protocol.Errors("logs-asks", asks.ToJsonString())).IsEmpty();
    }

    // Feature 0089 R7 (protocol 1.16, ADR-0100): the sample asks the scope supervisor, naming no harness or machine, and
    // its answer's entries are of the log supervisor, with nothing missing
    [Test]
    public async Task TheScopeSupervisorIsAskedAndAnswered()
    {
        var asks = JsonNode.Parse(Protocol.Sample("logs-asks"))!["asks"]!.AsArray();
        var ask = asks.Single(ask => (string?)ask!["scope"] == "supervisor")!.AsObject();
        await Assert.That(ask.ContainsKey("harness") || ask.ContainsKey("machine")).IsFalse();

        var answer = JsonNode.Parse(Protocol.Sample("logs-answer"))!.AsObject();
        answer["id"] = (string)ask["id"]!;
        answer["entries"]![0]!["log"] = "supervisor";
        answer["entries"]![0]!["source"] = "Cogito.Supervisor.Host.Work.WorkService";
        answer["missing"] = new JsonArray();
        await Assert.That(Protocol.Errors("logs-answer", answer.ToJsonString())).IsEmpty();
    }

    [Test]
    public async Task AnAnswerOfAnotherOutcomeOrLogIsInvalid()
    {
        var answer = JsonNode.Parse(Protocol.Sample("logs-answer"))!.AsObject();
        answer["outcome"] = "partial";
        await Assert.That(string.Join("\n", Protocol.Errors("logs-answer", answer.ToJsonString()))).Contains("outcome");

        answer = JsonNode.Parse(Protocol.Sample("logs-answer"))!.AsObject();
        answer["entries"]![0]!["log"] = "journal";
        await Assert.That(Protocol.Errors("logs-answer", answer.ToJsonString())).IsNotEmpty();

        var logs = JsonNode.Parse(Protocol.Sample("machine-logs"))!.AsObject();
        logs["missing"] = new JsonArray("journal");
        await Assert.That(Protocol.Errors("machine-logs", logs.ToJsonString())).IsNotEmpty();
    }

    [Test]
    public async Task AStepNamingNoAttemptIsInvalid()
    {
        var step = JsonNode.Parse(Protocol.Sample("step"))!.AsObject();
        step["subject"] = "harness-1";
        await Assert.That(string.Join("\n", Protocol.Errors("step", step.ToJsonString()))).Contains("subject");

        step = JsonNode.Parse(Protocol.Sample("step"))!.AsObject();
        step["number"] = 0;
        await Assert.That(string.Join("\n", Protocol.Errors("step", step.ToJsonString()))).Contains("number");

        step = JsonNode.Parse(Protocol.Sample("step"))!.AsObject();
        step["outcome"] = "cancelled";
        await Assert.That(Protocol.Errors("step", step.ToJsonString())).IsNotEmpty();
    }

    [Test]
    public async Task ThePreflightReportIsValid()
    {
        var platform = new Capturing();
        PreflightCheck[] checks = [PreflightCheck.Passed("launcher", "sudo -n runs the launcher."), PreflightCheck.Warning("disk", "12 GiB free.")];

        // as the preflight service builds it
        await platform.Client(LocalRegistration.Instance.Connector).ReportPreflightAsync(
            NodeId, [.. checks.Select(check => new PreflightCheckBody(check.Name, check.StatusName, check.Message))], CancellationToken.None);

        await Assert.That(Protocol.Errors("preflight-report", platform.Body)).IsEmpty();
    }

    [Test]
    public async Task TheCatalogueIsValid()
    {
        var platform = new Capturing();
        ProviderType[] types = [new ProviderType("this-machine", new SizeSpecification(8, 32768, 512, 300, "x64", "Ubuntu 24.04.3 LTS", 1, "NVIDIA L4"))];

        // as the host composes it, for a machine-bound kind, at its machine's location (ADR-0065)
        var catalogue = CatalogueComposer.Compose([new DeclaredEnvironment(new ConfiguredEnvironment(null, null, null, []), Locations.OfMachine("4b1d5c3a2e6f47a8b9c0d1e2f3a4b5c6"), types)]);
        await platform.Client(LocalRegistration.Instance.Connector).ReportCatalogueAsync(NodeId, catalogue.Body, CancellationToken.None);

        await Assert.That(Protocol.Errors("catalogue", platform.Body)).IsEmpty();
    }

    [Test]
    public async Task TheClientReadsAnAssignmentAndIgnoresWhatItDoesNotKnow()
    {
        var work = JsonNode.Parse(Protocol.Sample("work-assignments"))!.AsObject();
        work["paging"] = "added later";
        work["assignments"]![0]!["priority"] = new JsonObject { ["level"] = "high" };
        var json = work.ToJsonString();
        var platform = new Capturing(_ => Capturing.Json(HttpStatusCode.OK, json));

        var assignments = await platform.Client(LocalRegistration.Instance.Connector).GetWorkAsync(NodeId, CancellationToken.None);

        await Assert.That(Protocol.Errors("work-assignments", json)).IsEmpty();
        await Assert.That(assignments!.Assignments!.Count).IsEqualTo(2);
        var assignment = assignments.Assignments[0];
        await Assert.That(assignment.Harness).IsEqualTo(Harness);
        await Assert.That(assignment.Epoch).IsEqualTo(3);
        await Assert.That(assignment.Action).IsEqualTo(WorkAssignment.Deploy);
        await Assert.That(assignment.Target!.Run).IsEqualTo("running");
        await Assert.That(assignment.Bundles!.Single().Rid).IsEqualTo("linux-x64");
        await Assert.That(assignment.KeepKey).IsFalse();
        await Assert.That(assignment.KeyOf).IsNull();

        // a restored harness's removal keeping the key it read (feature 0036, protocol 1.8)
        var removal = assignments.Assignments[1];
        await Assert.That(removal.Action).IsEqualTo(WorkAssignment.Remove);
        await Assert.That(removal.KeepKey).IsTrue();
        await Assert.That(removal.KeyOf).IsEqualTo(Harness);

        // on its machine, which it holds with its location (feature 0061, protocol 1.12)
        await Assert.That(assignment.Machine).IsEqualTo(Machine);
        await Assert.That(assignments.Held!.Select(held => held.Machine)).IsEquivalentTo([Machine, Provisioned]);
        await Assert.That(assignments.Held!.Select(held => held.Location).Distinct()).IsEquivalentTo(["c93af13b7a01449a86dbfab4b3f7b0ec"]);

        // and its machine work: a provision, with its size and the version's bundles (ADR-0077)
        var machine = assignments.Machines!.Single();
        await Assert.That(machine.Machine).IsEqualTo(Provisioned);
        await Assert.That(machine.Epoch).IsEqualTo(1);
        await Assert.That(machine.Action).IsEqualTo(MachineAssignment.Provision);
        await Assert.That(machine.Size).IsEqualTo("b2s");
        await Assert.That(machine.Version).IsEqualTo("1.4.0");
        await Assert.That(machine.Bundles!.Single().Rid).IsEqualTo("linux-x64");
    }

    [Test]
    public async Task TheClientReadsTheProblemSample()
    {
        var platform = new Capturing(_ => Capturing.Json(HttpStatusCode.Conflict, Protocol.Sample("problem"), "application/problem+json"));

        var answer = await platform.Client(LocalRegistration.Instance.Connector).EnrollDetailedAsync(NodeId, "the-token", "the-key", CancellationToken.None);

        await Assert.That(answer.Outcome).IsEqualTo(EnrollOutcome.WrongKind);
        await Assert.That(answer.Detail).Contains("kind 'hetzner'");
    }

    private static IdentityKey Identity() => IdentityKey.Create();

    // a fork's provider that says nothing of what its kind means
    private sealed class Silent : ProviderRegistration
    {
        public override string Kind => "silent";

        public override IHarnessProvider Create(ProviderContext context) => throw new NotSupportedException();
    }
}
