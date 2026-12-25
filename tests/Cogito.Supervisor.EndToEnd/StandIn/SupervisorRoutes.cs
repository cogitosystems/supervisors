using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Sealing;
using Microsoft.AspNetCore.Http;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// The supervisor's routes beyond enrolment and presence: its work (work.md), its catalogue, its preflight, and its
/// machines and their work (machines.md).
/// </summary>
public sealed partial class StandInPlatform
{
    /// <summary>The size every assignment is placed on: the variant's one environment's one size.</summary>
    public const string Size = "echo";

    /// <summary>
    /// The location of the variant's one environment, the region <c>echo</c>, as catalogue-and-preflight.md says a scope's
    /// is derived (ADR-0065): computed here from the protocol, not by the supervisor's code, so that a supervisor
    /// reporting it checks the derivation too.
    /// </summary>
    public static readonly string Location = ScopeLocation("echo-test/stand-in/echo");

    /// <summary>
    /// The one machine the stand-in holds its supervisor (protocol 1.12, ADR-0076), at <see cref="Location"/>: every harness
    /// is assigned to it, and its machine work is on it.
    /// </summary>
    public const string Machine = "3f8e7d6c5b4a49388271605f4e3d2c1b";

    private readonly ConcurrentDictionary<string, StandInAssignment> assignments = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, StandInMachineWork> machineWork = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<JsonObject> logsAsks = new();
    private int epochs;

    private Answer? EnrolmentRefusal { get; set; }

    private Answer? CatalogueRefusal { get; set; }

    private bool KnowsNoSteps { get; set; }

    /// <summary>A new connection key for its supervisor, as its owner is shown one when it is added.</summary>
    public string IssueSupervisorKey() => this.Supervisor.IssueKey(this.Address);

    /// <summary>Refuses every enrolment of its supervisor from now on, with a problem (refusals.md).</summary>
    public void RefuseEnrolment(HttpStatusCode status, string type, string detail) =>
        this.EnrolmentRefusal = new Answer(status, Problem(status, type, detail), Problem: true);

    /// <summary>Refuses every catalogue of its supervisor from now on, with a problem (refusals.md).</summary>
    public void RefuseCatalogue(HttpStatusCode status, string type, string detail) =>
        this.CatalogueRefusal = new Answer(status, Problem(status, type, detail), Problem: true);

    // Answers every step 404 from now on, as a platform before protocol 1.14 does (work.md).
    public void KnowNoSteps() => this.KnowsNoSteps = true;

    // The steps the supervisor sent of an attempt on subject, in the order they came, whatever was answered.
    public IReadOnlyList<Received> Steps(string subject) =>
        [.. this.received.Where(seen => seen.Route == "steps" && seen.Body is { } body && body.GetProperty("subject").GetString() == subject)];

    /// <summary>
    /// Assigns <paramref name="harness"/> to its supervisor at a new epoch, replacing any live assignment of it, and says
    /// <c>work</c> on its stream. The bundle is the one released for <paramref name="version"/>, if any; the custody, if
    /// given, who holds the harness's store key (protocol 1.7); keep_key and key_of, if given, whether a removal keeps the
    /// key and whose key the harness reads (protocol 1.8).
    /// </summary>
    public StandInAssignment Assign(
        string harness, string action, string? version, int generation = 1, string run = "running", string? custody = null, bool keepKey = false, string? keyOf = null)
    {
        var bundle = version is null ? null : this.ReleaseOf(version);
        var assignment = new StandInAssignment(
            harness, Interlocked.Increment(ref this.epochs), action, version, generation, run, bundle?.Address, bundle?.Sha256, custody, keepKey, keyOf);
        this.assignments[harness] = assignment;
        this.Supervisor.Raise(EventNames.Work);
        return assignment;
    }

    /// <summary>
    /// Gives its supervisor machine work on its one machine, at a new epoch, replacing any live work on it, and says
    /// <c>work</c> on its stream (machines.md). A provision is made at <see cref="Size"/> and the version given, with its bundle.
    /// </summary>
    public StandInMachineWork AssignMachine(string action, string maintenance = "managed", string? version = null)
    {
        var work = new StandInMachineWork(
            Machine,
            Interlocked.Increment(ref this.epochs),
            action,
            action == "maintain" ? maintenance : null,
            action == "provision" ? Size : null,
            action == "provision" ? version : null);
        this.machineWork[work.Machine] = work;
        this.Supervisor.Raise(EventNames.Work);
        return work;
    }

    // Asks its supervisor for its machine's logs, or a harness's on it, and says logs on its stream (logs.md, protocol 1.15);
    // the ask's id.
    public string AskForLogs(string? harness = null)
    {
        var id = Guid.NewGuid().ToString("N");
        this.logsAsks.Enqueue(new JsonObject
        {
            ["id"] = id,
            ["scope"] = harness is null ? "machine" : "harness",
            ["harness"] = harness,
            ["machine"] = Machine,
        });
        this.Supervisor.Raise(EventNames.Logs);
        return id;
    }

    // Asks the supervisor for its own latest log lines (protocol 1.16, feature 0089), raising logs; answers the ask's id.
    public string AskForSupervisorLogs()
    {
        var id = Guid.NewGuid().ToString("N");
        this.logsAsks.Enqueue(new JsonObject { ["id"] = id, ["scope"] = "supervisor" });
        this.Supervisor.Raise(EventNames.Logs);
        return id;
    }

    // The supervisor's answers to asks for logs, in the order they came.
    public IReadOnlyList<JsonElement> LogsAnswers() =>
        [.. this.received.Where(seen => seen.Route == "logs" && seen.Body is not null).Select(seen => seen.Body!.Value)];

    /// <summary>The supervisor's reports on its machine work, in order.</summary>
    public IReadOnlyList<JsonElement> MachineWorkReports() =>
        [.. this.received.Where(seen => seen.Route == "machines/work/report" && seen.Body is not null).Select(seen => seen.Body!.Value)];

    private Answer SupervisorRoute(StandInNode node, string route, string? harness, HttpRequest request, byte[] body) =>
        route switch
        {
            "work" => this.Verified(node, route, Purposes.Work, request, body) ?? this.Work(),
            "work/report" => this.Verified(node, route, Purposes.WorkReport, request, body)
                ?? this.Checked(node, route, "work-report", body)
                ?? this.Report(harness!, body),
            "work/key" => this.Verified(node, route, Purposes.ConnectionKey, request, body)
                ?? this.Checked(node, route, "connection-key-request", body)
                ?? this.ReleaseConnectionKey(harness!, body),
            "catalogue" => this.Verified(node, route, Purposes.Catalogue, request, body)
                ?? this.Checked(node, route, "catalogue", body)
                ?? this.CatalogueRefusal
                ?? new Answer(HttpStatusCode.NoContent),
            "preflight" => this.Verified(node, route, Purposes.Preflight, request, body)
                ?? this.Checked(node, route, "preflight-report", body)
                ?? new Answer(HttpStatusCode.NoContent),
            "machines/report" => this.Verified(node, route, Purposes.MachineReport, request, body)
                ?? this.Checked(node, route, "machine-report", body)
                ?? new Answer(HttpStatusCode.NoContent),
            "machines/work/report" => this.Verified(node, route, Purposes.MachineWorkReport, request, body)
                ?? this.Checked(node, route, "machine-work-report", body)
                ?? this.ReportMachineWork(body),
            "steps" => this.KnowsNoSteps
                ? new Answer(HttpStatusCode.NotFound)
                : this.Verified(node, route, Purposes.Steps, request, body)
                    ?? this.Checked(node, route, "step", body)
                    ?? new Answer(HttpStatusCode.NoContent),
            "logs/take" => this.Verified(node, route, Purposes.LogsTake, request, body) ?? this.TakeLogs(),
            "logs" => this.Verified(node, route, Purposes.Logs, request, body)
                ?? this.Checked(node, route, "logs-answer", body)
                ?? new Answer(HttpStatusCode.NoContent),
            _ => new Answer(HttpStatusCode.NotFound),
        };

    // each ask is given once (logs.md)
    private Answer TakeLogs()
    {
        var asks = new JsonArray();
        while (this.logsAsks.TryDequeue(out var ask))
        {
            asks.Add(ask);
        }

        return new Answer(HttpStatusCode.OK, Own("logs-asks", new JsonObject { ["asks"] = asks }));
    }

    private Answer Work()
    {
        var assignments = new JsonArray();
        foreach (var assignment in this.assignments.Values.OrderBy(assignment => assignment.Epoch))
        {
            assignments.Add(new JsonObject
            {
                ["harness"] = assignment.Harness,
                ["epoch"] = assignment.Epoch,
                ["expires_at"] = DateTimeOffset.UtcNow.AddMinutes(10).ToString("O"),
                ["action"] = assignment.Action,
                ["keep_data"] = false,
                ["version"] = assignment.Version,
                ["target"] = new JsonObject { ["generation"] = assignment.Generation, ["run"] = assignment.Run },
                ["runtime"] = "echo",
                ["bundles"] = assignment.Address is null
                    ? null
                    : new JsonArray(new JsonObject { ["rid"] = EchoBundle.Rid, ["address"] = assignment.Address, ["sha256"] = assignment.Sha256 }),
                ["machine"] = Machine,
                ["custody"] = assignment.Custody,
                ["keep_key"] = assignment.KeepKey,
                ["key_of"] = assignment.KeyOf,
            });
        }

        var machines = new JsonArray();
        foreach (var work in this.machineWork.Values.OrderBy(work => work.Epoch))
        {
            var bundle = work.Version is null ? null : this.ReleaseOf(work.Version);
            machines.Add(new JsonObject
            {
                ["machine"] = work.Machine,
                ["epoch"] = work.Epoch,
                ["expires_at"] = DateTimeOffset.UtcNow.AddMinutes(10).ToString("O"),
                ["action"] = work.Action,
                ["maintenance"] = work.Maintenance,
                ["size"] = work.Size,
                ["version"] = work.Version,
                ["bundles"] = bundle is null
                    ? null
                    : new JsonArray(new JsonObject { ["rid"] = EchoBundle.Rid, ["address"] = bundle.Value.Address, ["sha256"] = bundle.Value.Sha256 }),
            });
        }

        return new Answer(HttpStatusCode.OK, Own("work-assignments", new JsonObject
        {
            ["assignments"] = assignments,
            ["machines"] = machines,
            ["held"] = new JsonArray(new JsonObject { ["machine"] = Machine, ["location"] = Location }),
        }));
    }

    // a report on machine work is answered as a harness's is (machines.md)
    private Answer ReportMachineWork(byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        if (!report.RootElement.TryGetProperty("machine", out var machine)
            || this.machineWork.GetValueOrDefault(machine.GetString() ?? string.Empty) is not { } work)
        {
            return new Answer(HttpStatusCode.NotFound);
        }

        if (work.Epoch != report.RootElement.GetProperty("epoch").GetInt32())
        {
            return new Answer(
                HttpStatusCode.Conflict,
                Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType, $"Machine {work.Machine} has work at epoch {work.Epoch} now."),
                Problem: true);
        }

        if (report.RootElement.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String)
        {
            this.machineWork.TryRemove(new KeyValuePair<string, StandInMachineWork>(work.Machine, work));
        }

        return new Answer(HttpStatusCode.NoContent);
    }

    private Answer Report(string harness, byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        if (this.assignments.GetValueOrDefault(harness) is not { } assignment)
        {
            return new Answer(HttpStatusCode.NotFound);
        }

        if (assignment.Epoch != report.RootElement.GetProperty("epoch").GetInt32())
        {
            return AssignmentLost(assignment);
        }

        // the report that ends it ends it: work no longer answers it
        if (report.RootElement.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String)
        {
            this.assignments.TryRemove(new KeyValuePair<string, StandInAssignment>(harness, assignment));
        }

        return new Answer(HttpStatusCode.NoContent);
    }

    private Answer ReleaseConnectionKey(string harness, byte[] body)
    {
        using var ask = JsonDocument.Parse(body);
        if (this.assignments.GetValueOrDefault(harness) is not { } assignment)
        {
            return new Answer(HttpStatusCode.NotFound);
        }

        if (assignment.Epoch != ask.RootElement.GetProperty("epoch").GetInt32())
        {
            return AssignmentLost(assignment);
        }

        // asking issues a new key, and retires the identity the harness had (work.md)
        var key = this.Harness(harness).IssueKey(this.Address);
        var ephemeral = Base64Url.DecodeFromChars(ask.RootElement.GetProperty("ephemeral_key").GetString());
        return Released(Hpke.Seal(ephemeral, SealingInfo.ConnectionKey(Tenant, Guid.ParseExact(harness, "N")), [], Encoding.UTF8.GetBytes(key)));
    }

    private static Answer AssignmentLost(StandInAssignment assignment) =>
        new(
            HttpStatusCode.Conflict,
            Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType, $"Harness {assignment.Harness} is assigned at epoch {assignment.Epoch} now."),
            Problem: true);

    // HMAC-SHA256 keyed by the context over the scope, its first 16 bytes shaped as a version 4 UUID (ADR-0065)
    private static string ScopeLocation(string scope)
    {
        var hash = System.Security.Cryptography.HMACSHA256.HashData(Convert.FromHexString("63a1b00a387e49ad8f61bc9fe700976f"), Encoding.UTF8.GetBytes(scope));
        var id = hash[..16];
        id[6] = (byte)((id[6] & 0x0F) | 0x40);
        id[8] = (byte)((id[8] & 0x3F) | 0x80);
        return Convert.ToHexStringLower(id);
    }
}
