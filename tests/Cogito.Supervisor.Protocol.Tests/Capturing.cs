using System.Net;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>A platform that records what the client sends, and answers as it is told: <c>204</c> unless told otherwise.</summary>
internal sealed class Capturing(Func<HttpRequestMessage, HttpResponseMessage>? answer = null) : HttpMessageHandler
{
    public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

    public string Body => this.Requests.Single().Body;

    /// <summary>A client of <paramref name="connector"/> over this platform.</summary>
    public ConnectionClient Client(Connector connector) =>
        new(new HttpClient(this) { BaseAddress = new Uri("http://platform.test/") }, connector);

    public static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, mediaType) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        this.Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
        return answer?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.NoContent);
    }
}
