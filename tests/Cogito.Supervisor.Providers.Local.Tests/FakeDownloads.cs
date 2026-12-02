using System.Net;
using System.Security.Cryptography;
using System.Text;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary>
/// A release of the runtime <c>echo</c> as the platform hands it out (cogito2 ADR-0454): a bundle a runtime identifier,
/// each at its address on the download host with its SHA-256. A bundle's content is its own file name, so that what was
/// given to Setup says which bundle it was.
/// </summary>
internal static class EchoRelease
{
    public const string Runtime = "echo";

    public static string Address(string version, string rid) => $"https://downloads.test/harness/echo/{version}/echo-{version}-{rid}.tar.gz";

    public static byte[] Content(string address) => Encoding.UTF8.GetBytes(Path.GetFileName(new Uri(address).AbsolutePath));

    public static string Sha256(string address) => Convert.ToHexStringLower(SHA256.HashData(Content(address)));

    public static IReadOnlyList<WorkBundle> Bundles(string version, params string[] rids) =>
        [.. rids.Select(rid => new WorkBundle(rid, Address(version, rid), Sha256(Address(version, rid))))];
}

/// <summary>The download host: each address answers its bundle, unless it is missing, replaced or cut short.</summary>
internal sealed class FakeDownloads : HttpMessageHandler
{
    public List<string> Requested { get; } = [];

    /// <summary>Every address answers 404.</summary>
    public bool Missing { get; set; }

    /// <summary>Every address answers these bytes instead of its bundle.</summary>
    public byte[]? Replaced { get; set; }

    /// <summary>Every download fails part-way through its content.</summary>
    public bool CutShort { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!.AbsoluteUri;
        lock (this.Requested)
        {
            this.Requested.Add(address);
        }

        if (this.Missing)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "Not Found" });
        }

        var content = this.Replaced ?? EchoRelease.Content(address);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = this.CutShort ? new StreamContent(new CutShortStream(content)) : new ByteArrayContent(content),
        });
    }

    /// <summary>A body whose connection drops after its first bytes.</summary>
    private sealed class CutShortStream(byte[] content) : MemoryStream(content)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            this.Position > 0
                ? throw new IOException("The connection was reset.")
                : base.ReadAsync(buffer[..Math.Min(buffer.Length, 4)], cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            this.Position > 0 ? throw new IOException("The connection was reset.") : base.Read(buffer, offset, Math.Min(count, 4));
    }
}
