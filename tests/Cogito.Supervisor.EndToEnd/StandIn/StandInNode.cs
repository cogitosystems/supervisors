using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// One of the stand-in's nodes: its supervisor, or a harness it assigned, with the token its connection key carries,
/// the identity key it enrolled, the store key the stand-in holds for it, and its open event streams.
/// </summary>
public sealed class StandInNode
{
    public const string Supervisors = "supervisors";

    public const string Harnesses = "harnesses";

    private readonly ConcurrentDictionary<Channel<string>, byte> streams = new();

    internal StandInNode(string routes, string id)
    {
        this.Routes = routes;
        this.Id = id;
    }

    /// <summary>Its routes' segment: <see cref="Supervisors"/> or <see cref="Harnesses"/>.</summary>
    public string Routes { get; }

    /// <summary>Its id, 32 lower-case hexadecimal digits.</summary>
    public string Id { get; }

    /// <summary>The token its latest connection key carries.</summary>
    public string? Token { get; private set; }

    /// <summary>The identity key it enrolled, base64 SubjectPublicKeyInfo; none before it enrolled, or once a new key was issued.</summary>
    public string? Enrolled { get; internal set; }

    /// <summary>The store key the stand-in holds for it and releases at every start (store-key.md).</summary>
    public byte[] StoreKey { get; } = RandomNumberGenerator.GetBytes(32);

    internal bool TokenUsed { get; set; }

    /// <summary>A new connection key for it, as its owner is shown one: the identity it had enrolled is retired (cogito2 ADR-0260).</summary>
    public string IssueKey(Uri platform)
    {
        this.Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        this.TokenUsed = false;
        this.Enrolled = null;
        return new ConnectionKey(platform, this.Id, this.Token).Encode();
    }

    /// <summary>Sends <paramref name="name"/> on every stream it holds open.</summary>
    internal void Raise(string name)
    {
        foreach (var stream in this.streams.Keys)
        {
            stream.Writer.TryWrite(name);
        }
    }

    /// <summary>Ends every stream it holds open.</summary>
    internal void EndStreams()
    {
        foreach (var stream in this.streams.Keys)
        {
            stream.Writer.TryComplete();
        }
    }

    internal Channel<string> OpenStream()
    {
        var stream = Channel.CreateUnbounded<string>();
        this.streams[stream] = 0;
        return stream;
    }

    internal void CloseStream(Channel<string> stream) => this.streams.TryRemove(stream, out _);
}
