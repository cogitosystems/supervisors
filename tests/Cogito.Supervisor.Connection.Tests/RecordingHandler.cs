using System.Collections.Concurrent;
using System.Net;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// Stub <see cref="HttpMessageHandler"/> that records each request's path and body and
/// returns a per-request status, signalling when the first heartbeat is seen.
/// </summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> responder;
    private readonly TaskCompletionSource heartbeatSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource enrollSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int heartbeatCount;

    public RecordingHandler(Func<HttpRequestMessage, HttpStatusCode> responder)
        : this(request => new HttpResponseMessage(responder(request)))
    {
    }

    /// <summary>A handler whose responder answers with a whole response, for a status that carries a body.</summary>
    public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        this.responder = responder;
    }

    /// <summary>A problem (RFC 7807) of that status and type, as the platform answers a refusal it explains.</summary>
    public static HttpResponseMessage Problem(HttpStatusCode status, string type, string? detail = null) =>
        new(status)
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { type, title = "Refused", status = (int)status, detail }),
                System.Text.Encoding.UTF8,
                "application/problem+json"),
        };

    public ConcurrentQueue<(string Path, string Body)> Requests { get; } = new();

    /// <summary>Completes when a request to a <c>/heartbeat</c> path is received.</summary>
    public Task HeartbeatSeen => this.heartbeatSeen.Task;

    /// <summary>Completes when a request to an <c>/enroll</c> path is received.</summary>
    public Task EnrollSeen => this.enrollSeen.Task;

    /// <summary>Number of heartbeat requests received so far.</summary>
    public int HeartbeatCount => Volatile.Read(ref this.heartbeatCount);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        this.Requests.Enqueue((path, body));

        if (path.EndsWith("/heartbeat", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref this.heartbeatCount);
            this.heartbeatSeen.TrySetResult();
        }
        else if (path.EndsWith("/enroll", StringComparison.Ordinal))
        {
            this.enrollSeen.TrySetResult();
        }

        return this.responder(request);
    }
}
