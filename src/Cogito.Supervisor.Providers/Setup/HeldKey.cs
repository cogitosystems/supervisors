namespace Cogito.Supervisor.Providers.Setup;

// A harness's store key held by its supervisor (feature 0031, ADR-0047), read from its vault for one install and sealed
// to the harness's machine there (ADR-0056): the base64 of its 32 bytes, as Setup's --store-key-sealed opens to. It is in
// memory only between being read and sealed, and never logged: ToString says nothing of it.
public sealed class HeldKey
{
    public HeldKey(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.Value = value;
    }

    public string Value { get; }

    public override string ToString() => "HeldKey(redacted)";
}
