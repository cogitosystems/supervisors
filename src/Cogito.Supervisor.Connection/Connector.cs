namespace Cogito.Supervisor.Connection;

/// <summary>
/// What differs between the programs that connect to the control plane (ADR-0261): the routes its enrol, heartbeat
/// and goodbye live under (<c>harnesses</c> / <c>supervisors</c>) and the name its identity key is saved under in the
/// host's secret store. Declared once per host at composition. Both names are a compatibility surface (ADR-0014): a
/// program that has connected must still find its key and its routes.
/// </summary>
public sealed record Connector(string Routes, string IdentityKeyName)
{
    /// <summary>The gateway, which connects for its harness (ADR-0258).</summary>
    public static Connector Gateway { get; } = new("harnesses", "harness-private-key");

    /// <summary>The supervisor.</summary>
    public static Connector Supervisor { get; } = new("supervisors", "supervisor-private-key");

    /// <summary>
    /// The kind of place a supervisor runs harnesses in, a slug it reports when it enrolls: <c>local</c>. A program
    /// that reports none, as the gateway does, sends none.
    /// </summary>
    public string? Provider { get; init; }

    /// <summary>Whether the provider is bound to its machine, reported with <see cref="Provider"/> (ADR-0012).</summary>
    public bool MachineBound { get; init; }

    /// <summary>
    /// Whether the provider holds its harnesses' store keys when their owners choose, reported with
    /// <see cref="Provider"/> as <c>holds_keys</c> when true (feature 0031, protocol <c>1.7</c>).
    /// </summary>
    public bool HoldsKeys { get; init; }

    /// <summary>
    /// The host it reports with enrolment and the heartbeat: by default <see cref="HostReport.Current"/>, which a host
    /// gives the store key's source and what protects the store once its store is settled (ADR-0038).
    /// </summary>
    public HostReport Host { get; init; } = HostReport.Current;

    /// <summary>
    /// What the supervisor is called, reported with <see cref="Provider"/> at enrolment only (<c>name</c>, protocol
    /// <c>1.9</c>, ADR-0067): 1 to 64 characters, or none.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>The most characters a <see cref="Name"/> holds.</summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// The name a supervisor reports (ADR-0067): the one it is given when there is one, else the machine's host name,
    /// trimmed and cut to <see cref="MaxNameLength"/>; none when both are empty.
    /// </summary>
    public static string? NameOf(string? given, string? hostName) =>
        (string.IsNullOrWhiteSpace(given) ? hostName : given)?.Trim() is { Length: > 0 } name
            ? name.Length > MaxNameLength ? name[..MaxNameLength].TrimEnd() : name
            : null;
}
