namespace Cogito.Supervisor.Secrets;

/// <summary>
/// The key sources a node can name at start with <c>--key-source</c> (ADR-0263, ADR-0280), lower-case on the command
/// line: where the key that opens its <c>secrets.dat</c> comes from.
/// </summary>
public enum StoreKeySource
{
    /// <summary>The systemd credential <c>store-key</c>, which the unit loads with <c>LoadCredentialEncrypted=</c>.</summary>
    Systemd,

    /// <summary>A key the process makes on first start and keeps as <c>secrets.key</c>, protected by DPAPI. Windows only.</summary>
    Dpapi,

    /// <summary>An Azure Key Vault secret, named by <c>--key-source-uri</c> and read through the workload identity (ADR-0265).</summary>
    KeyVault,

    /// <summary>The configuration value <c>StoreKey</c>: user secrets in Development, an injected environment variable elsewhere.</summary>
    Configuration,

    /// <summary>
    /// A key Cogito² holds and releases to the node at every start, for a host with nothing to seal a key with (ADR-0271,
    /// ADR-0276). The source itself is <c>Cogito.Supervisor.Connection</c>'s, which a host adds as it adds <c>keyvault</c>.
    /// </summary>
    Cogito2,
}
