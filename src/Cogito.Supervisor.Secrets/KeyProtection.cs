namespace Cogito.Supervisor.Secrets;

/// <summary>
/// What protects a node's secret store, as it reports it in <c>key_protection</c> (ADR-0038): each key source answers
/// one as its <see cref="IStoreKeySource.Protection"/>. Reported, never relied on. A value is added only in a minor
/// version of the protocol, and never changes meaning.
/// </summary>
public static class KeyProtection
{
    /// <summary>Sealed with this machine's TPM: the disk alone doesn't give it away (<c>systemd</c>, ADR-0039).</summary>
    public const string Hardware = "hardware";

    /// <summary>Held in a cloud vault, read through the workload identity (a store such as <c>Store=keyvault</c> or <c>Store=secretsmanager</c>).</summary>
    public const string Vault = "vault";

    /// <summary>Released by Cogito² at every start (<c>cogito2</c>); disabling the node stops it.</summary>
    public const string Platform = "platform";

    /// <summary>Protected by the operating-system account the node runs as (<c>dpapi</c>).</summary>
    public const string Account = "account";

    /// <summary>Sealed with a secret on the same disk: whoever has the disk has the key (<c>systemd</c>, ADR-0039).</summary>
    public const string Disk = "disk";

    /// <summary>Given in configuration, in the clear to whoever can read it (<c>configuration</c>).</summary>
    public const string Configuration = "configuration";

    /// <summary>Whether <paramref name="value"/> is one of the six, exactly as written.</summary>
    public static bool IsKnown(string? value) =>
        value is Hardware or Vault or Platform or Account or Disk or Configuration;
}
