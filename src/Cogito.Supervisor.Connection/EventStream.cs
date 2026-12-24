using System.Runtime.CompilerServices;
using System.Text;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// Reads the names of the events on a gateway's stream (ADR-0274) or a supervisor's (ADR-0300): Server-Sent Events, of which only the name matters,
/// since an event says that something waits and never what. Comments, which the platform sends when the stream has
/// been quiet, are passed over. The enumeration ends when the stream does.
/// </summary>
public static class EventStream
{
    /// <summary>The first event, sent once the stream is subscribed.</summary>
    public const string Ready = "ready";

    /// <summary>A set or a removal waits for this gateway.</summary>
    public const string Secrets = "secrets";

    /// <summary>This supervisor was given work: read its assignments (ADR-0300).</summary>
    public const string Work = "work";

    /// <summary>This gateway's configuration may have changed: fetch it, and apply it when its version differs (ADR-0310).</summary>
    public const string Configuration = "configuration";

    /// <summary>An owner asked this supervisor to check itself: run its preflight and report it (ADR-0329).</summary>
    public const string Preflight = "preflight";

    // Logs were asked of this supervisor: take them, read and answer each (protocol 1.15, ADR-0098).
    public const string Logs = "logs";

    public static async IAsyncEnumerable<string> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string? name = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length == 0)
            {
                // a blank line ends an event
                if (name is not null)
                {
                    yield return name;
                    name = null;
                }
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                name = line["event:".Length..].Trim();
            }
        }
    }
}
