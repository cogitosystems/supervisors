namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Where a node's store key comes from (ADR-0263). The sources here and in <c>Cogito.Supervisor.Secrets.Azure</c>
/// implement it, and a custom supervisor composes its own.
/// </summary>
public interface IStoreKeySource
{
    /// <summary>
    /// What to call this source in the start's log line and in a refusal: its name, and where it looks. Never the key.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// The 32-byte store key, read once at start. The caller zeroes it when the store is open.
    /// </summary>
    /// <param name="dataDirectory">The node's data folder, which holds <c>secrets.dat</c>.</param>
    /// <exception cref="StoreKeyException">The source has no key, or what it holds is not one.</exception>
    byte[] Read(string dataDirectory);
}
