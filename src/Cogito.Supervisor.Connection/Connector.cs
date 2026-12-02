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

    /// <summary>Whether an environment of the provider's kind holds one harness, reported with <see cref="Provider"/> (ADR-0012).</summary>
    public bool HoldsOneHarness { get; init; }
}
