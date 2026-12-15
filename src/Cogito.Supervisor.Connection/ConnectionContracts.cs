using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// Enrollment payload: the single-use token, this node's public key (base64 SPKI) and, from a node that reports one,
/// the provider it runs harnesses on and what its kind means: whether it is bound to its machine (ADR-0012), with its
/// build digest (ADR-0018), its store key's source and what protects its store (ADR-0038), and whether it holds its
/// harnesses' store keys (<c>holds_keys</c>, protocol <c>1.7</c>, ADR-0047), sent only when it does, and what it is called
/// (<c>name</c>, protocol <c>1.9</c>, ADR-0067), and the rest of its host report: its operating system, architecture and
/// version (protocol <c>1.10</c>, ADR-0073), from which, with its kind and build, the platform judges it Official at
/// enrolment, and where it is deployed (<c>deployment</c>, protocol <c>1.13</c>, ADR-0090), its keys as written.
/// Each is left out when it is null.
/// </summary>
public sealed record EnrollRequest(
    string EnrollmentToken,
    string PublicKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MachineBound = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Build = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeySource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeyProtection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HoldsKeys = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Os = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Architecture = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Deployment = null);

/// <summary>
/// A signed heartbeat (also used for goodbye): a UTC timestamp and a base64 ECDSA signature, and on a heartbeat the
/// node's <see cref="HostReport"/>. The signature covers the id and timestamp only, the canonical assertion every node
/// signs (ADR-0004); the host rides beside it, as information rather than proof, and is left out when it is null.
/// </summary>
public sealed record SignedBeat(
    DateTimeOffset TimestampUtc,
    string Signature,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Os = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Architecture = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Build = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeySource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeyProtection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Deployment = null);

/// <summary>Asking for the store key: the uncompressed P-256 point made for this request alone, base64url (ADR-0270).</summary>
public sealed record ReleaseRequest(string EphemeralKey);

/// <summary>The store key sealed to that point, base64url, and the tenant its <c>info</c> names.</summary>
public sealed record ReleaseResponse(string? SealedKey, string? Tenant);

/// <summary>A secret's name and version, as a gateway reports and acknowledges them.</summary>
public sealed record SecretVersion(string Name, int Version);

/// <summary>A gateway's report: the public half of its sealing key, base64url SubjectPublicKeyInfo, and what its store holds (ADR-0273).</summary>
public sealed record SecretsReport(string SealingKey, IReadOnlyList<SecretVersion> Secrets);

/// <summary>An operation relayed to a gateway: <c>set</c> with its sealed value, base64url, or <c>remove</c> (ADR-0274).</summary>
public sealed record SecretOperation(string? Op, string? Name, int Version, string? Sealed)
{
    public const string Set = "set";

    public const string Remove = "remove";
}

/// <summary>What waits for a gateway, with the tenant each sealed value's <c>info</c> names.</summary>
public sealed record SecretOperations(string? Tenant, IReadOnlyList<SecretOperation>? Operations);

/// <summary>What a gateway did.</summary>
public sealed record SecretsAcknowledgement(IReadOnlyList<SecretVersion> Done);

/// <summary>The target an assignment reaches: the harness's desired generation and the run state it is to be left in.</summary>
public sealed record WorkTarget(int Generation, string? Run);

/// <summary>A bundle of an assignment's release for one runtime identifier: where to download it and its SHA-256 (ADR-0454).</summary>
public sealed record WorkBundle(string Rid, string Address, string Sha256);

/// <summary>
/// One of a supervisor's live assignments (ADR-0300, ADR-0304): the harness, the machine its gateway is on (protocol
/// <c>1.12</c>, ADR-0075), which <see cref="WorkAssignments.Held"/> places in an environment, the epoch every report carries, when it
/// expires unless a report renews it, the one action to take, whether a removal keeps the data, the version to run
/// (none: the supervisor's own build), and the target it reaches; then the runtime the harness runs and its release's
/// bundles (ADR-0454), which a platform before feature 0184 sends neither of; and who holds the harness's store key,
/// <c>cogito2</c> or <c>supervisor</c> (<see cref="Custody"/>, protocol <c>1.7</c>, ADR-0047), absent read as
/// <c>cogito2</c>; then, since protocol <c>1.8</c> (ADR-0059), whether a removal keeps the harness's key in the
/// supervisor's vault (<see cref="KeepKey"/>), and the harness whose key it reads (<see cref="KeyOf"/>), absent read
/// as the harness itself.
/// </summary>
public sealed record WorkAssignment(
    string Harness,
    string Machine,
    int Epoch,
    DateTimeOffset ExpiresAt,
    string Action,
    bool KeepData,
    string? Version,
    WorkTarget? Target,
    string? Runtime = null,
    IReadOnlyList<WorkBundle>? Bundles = null,
    string? Custody = null,
    bool KeepKey = false,
    string? KeyOf = null)
{
    /// <summary>The platform holds the harness's store key (cogito2 ADR-0543): the default, and what an absent custody is.</summary>
    public const string Cogito2Custody = "cogito2";

    /// <summary>The harness's supervisor holds its store key in its vault (cogito2 ADR-0543, ADR-0047).</summary>
    public const string SupervisorCustody = "supervisor";

    public const string Deploy = "deploy";

    public const string Update = "update";

    public const string Restart = "restart";

    public const string Stop = "stop";

    public const string Start = "start";

    public const string Remove = "remove";
}

/// <summary>
/// A piece of machine work the platform gives a supervisor (feature 0029, ADR-0044, protocol <c>1.6</c>): the machine,
/// by its id, 32 hexadecimal digits (protocol <c>1.12</c>, ADR-0075); the epoch every report carries; when it expires
/// unless a report renews it; the one action to take, the machine's lifecycle (<c>provision</c>, <c>start</c>,
/// <c>stop</c>, <c>deprovision</c>) or its upkeep (<c>update</c>, <c>reboot</c>, <c>maintain</c>); the maintenance
/// level the environment's owner chose, which <c>maintain</c> configures the machine to; and on a <c>provision</c>, the
/// machine's size and the current version and its bundles, which bootstrap the server (ADR-0077).
/// </summary>
public sealed record MachineAssignment(
    string Machine,
    int Epoch,
    DateTimeOffset ExpiresAt,
    string Action,
    string? Maintenance = null,
    string? Size = null,
    string? Version = null,
    IReadOnlyList<WorkBundle>? Bundles = null)
{
    public const string Provision = "provision";

    public const string Start = "start";

    public const string Stop = "stop";

    public const string Update = "update";

    public const string Reboot = "reboot";

    public const string Maintain = "maintain";

    public const string Deprovision = "deprovision";

    /// <summary>The machine as a log line names it: <c>machine 3f8e…</c>.</summary>
    public string Named => $"machine {this.Machine}";
}

/// <summary>
/// A machine the platform has a supervisor hold (protocol <c>1.12</c>, ADR-0076): its id, 32 hexadecimal digits, and its
/// environment's location in the supervisor's catalogue.
/// </summary>
public sealed record HeldMachine(string Machine, string Location);

/// <summary>
/// A supervisor's live assignments, its live machine work (feature 0029, protocol <c>1.6</c>), and the machines it holds
/// (protocol <c>1.12</c>, ADR-0076), which a platform before <c>1.12</c> doesn't send: it then holds none.
/// </summary>
public sealed record WorkAssignments(
    IReadOnlyList<WorkAssignment>? Assignments,
    IReadOnlyList<MachineAssignment>? Machines = null,
    IReadOnlyList<HeldMachine>? Held = null);

/// <summary>
/// A supervisor's report on an assignment (ADR-0295, ADR-0296): its epoch, the phase it observes, a message, its
/// provider's reference for the machine, and <c>done</c> or <c>failed</c> when it ends the assignment; the null ones
/// are left out.
/// </summary>
public sealed record WorkReport(
    int Epoch,
    string Phase,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);

/// <summary>One check of a supervisor's preflight (ADR-0329): a slug, <c>passed</c>, <c>warning</c> or <c>failed</c>, and a message for people.</summary>
public sealed record PreflightCheckBody(string Name, string Status, string Message);

/// <summary>A supervisor's preflight report: its checks, at most 32.</summary>
public sealed record PreflightReport(IReadOnlyList<PreflightCheckBody> Checks);

// A supervisor's catalogue (ADR-0462): every environment it deploys into, each with its sizes and their specifications.
public sealed record CatalogueBody(IReadOnlyList<CatalogueEnvironmentBody> Environments);

// An environment, named by its location (protocol 1.9, ADR-0064).
public sealed record CatalogueEnvironmentBody(
    string Location,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tier,
    IReadOnlyList<CatalogueSizeBody> Sizes);

public sealed record CatalogueSizeBody(
    string Key,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tier,
    bool Default,
    int Vcpu,
    int MemoryMib,
    int DiskGib,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DiskFreeGib,
    string Architecture,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Os,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CatalogueGpuBody? Gpu);

public sealed record CatalogueGpuBody(int Count, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Model);

/// <summary>
/// A supervisor's report of one of the machines it holds (feature 0029, ADR-0043): the machine, by its id (protocol
/// <c>1.12</c>, ADR-0076); then the machine as Setup's <c>machine-status</c> says it is, every field written, nulls too.
/// </summary>
public sealed record MachineReport(
    string Machine,
    string? Os,
    int UpdatesPending,
    int? SecurityUpdatesPending,
    bool RebootRequired,
    DateTimeOffset? LastUpdatedAt,
    DateTimeOffset? BootedAt,
    string? Maintenance);

/// <summary>
/// A supervisor's report on a piece of machine work (feature 0029, ADR-0044): the machine, by its id, as the work names
/// it (protocol <c>1.12</c>); its epoch; the phase it observes, <c>pending</c>, <c>provisioning</c>, <c>starting</c>,
/// <c>running</c>, <c>stopping</c>, <c>rebooting</c>, <c>removing</c>, <c>done</c> or <c>failed</c>; a message; and
/// <c>done</c> or <c>failed</c> when it ends the work. The null ones are left out.
/// </summary>
public sealed record MachineWorkReport(
    string Machine,
    int Epoch,
    string Phase,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);

/// <summary>Asking for an assigned harness's connection key (ADR-0298): the epoch, and a P-256 point made for this request alone, base64url.</summary>
public sealed record ConnectionKeyRequest(int Epoch, string EphemeralKey);

/// <summary>A harness's configuration as the platform answers it: its version and the composed document (ADR-0309, ADR-0310).</summary>
public sealed record ConfigurationResponse(string? Version, System.Text.Json.Nodes.JsonObject? Document);

/// <summary>
/// A gateway's report on a configuration (ADR-0311): <c>{ version, applied: true, warnings }</c> when it applied it, or
/// <c>{ version, errors }</c> when it rejected it; the null ones are left out.
/// </summary>
public sealed record ConfigurationReport(
    string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Applied,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Warnings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Errors);

/// <summary>
/// Source-generated serializer for the node-side wire DTOs. Duplicated from the
/// platform side deliberately — the two hosts share no contract assembly.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(EnrollRequest))]
[JsonSerializable(typeof(SignedBeat))]
[JsonSerializable(typeof(ReleaseRequest))]
[JsonSerializable(typeof(ReleaseResponse))]
[JsonSerializable(typeof(SecretsReport))]
[JsonSerializable(typeof(SecretOperations))]
[JsonSerializable(typeof(SecretsAcknowledgement))]
[JsonSerializable(typeof(WorkAssignments))]
[JsonSerializable(typeof(HeldMachine))]
[JsonSerializable(typeof(WorkReport))]
[JsonSerializable(typeof(ConnectionKeyRequest))]
[JsonSerializable(typeof(PreflightReport))]
[JsonSerializable(typeof(CatalogueBody))]
[JsonSerializable(typeof(MachineReport))]
[JsonSerializable(typeof(MachineWorkReport))]
[JsonSerializable(typeof(ConfigurationResponse))]
[JsonSerializable(typeof(ConfigurationReport))]
public sealed partial class ConnectionJsonContext : JsonSerializerContext
{
}
