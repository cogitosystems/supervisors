using System.Buffers.Text;

namespace Cogito.Supervisor.Host.Work;

// The supervisor's own secrets, in the text forms they are held, which every attempt's steps are redacted of (feature 0087
// R9, ADR-0095): its store key and its identity key's private half. Filled at start, where the store is opened and the
// identity built; read by each step scope as it opens.
public sealed class StepSecrets
{
    private readonly Lock gate = new();
    private readonly HashSet<string> values = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Values
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.values];
            }
        }
    }

    // A key as bytes: as base64, base64url and hexadecimal.
    public void AddKey(ReadOnlySpan<byte> key)
    {
        this.Add(Convert.ToBase64String(key));
        this.Add(Base64Url.EncodeToString(key));
        this.Add(Convert.ToHexStringLower(key));
    }

    // A key as the base64 it is held in: as it is, and as base64url, and each line of the PEM body it would make.
    public void AddBase64(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        this.Add(key);
        this.Add(key.TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        for (var at = 0; at + 64 < key.Length; at += 64)
        {
            this.Add(key.Substring(at, 64));
        }
    }

    private void Add(string value)
    {
        lock (this.gate)
        {
            this.values.Add(value);
        }
    }
}
