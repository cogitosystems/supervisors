using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Host.Work;

// A store key source whose key, as it is read, is remembered by the steps' redaction (feature 0087 R9, ADR-0095) in its
// text forms; the bytes are zeroed by whoever opens the store, as before.
internal sealed class RememberedStoreKey(IStoreKeySource source, StepSecrets secrets) : IStoreKeySource
{
    public string Description => source.Description;

    public string? Protection => source.Protection;

    public byte[] Read(string dataDirectory)
    {
        var key = source.Read(dataDirectory);
        secrets.AddKey(key);
        return key;
    }
}
