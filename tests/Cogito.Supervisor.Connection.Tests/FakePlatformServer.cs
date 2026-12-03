using System.Net;
using System.Net.Sockets;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// A <see cref="FakePlatform"/> behind a real address on this machine, for a host started whole, which reaches the
/// platform only by the address its connection key names.
/// </summary>
public sealed class FakePlatformServer : IDisposable
{
    // how many free ports are tried before giving up: a port found free can be taken before the listener binds it, by a
    // test running beside this one
    private const int Attempts = 10;

    private readonly HttpListener listener;
    private readonly HttpMessageInvoker platform;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task serving;

    public FakePlatformServer(FakePlatform platform)
    {
        this.platform = new HttpMessageInvoker(platform, disposeHandler: false);
        (this.listener, this.Address) = Listen();
        this.serving = Task.Run(this.ServeAsync);
    }

    public Uri Address { get; }

    public void Dispose()
    {
        this.stopping.Cancel();
        this.listener.Close();
        try
        {
            this.serving.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // the listener closed under a waiting accept
        }

        this.platform.Dispose();
        this.stopping.Dispose();
    }

    // a listener started on a free loopback port, another tried when the one found is taken before it binds
    private static (HttpListener Listener, Uri Address) Listen()
    {
        for (var attempt = 1; ; attempt++)
        {
            var address = new Uri($"http://127.0.0.1:{FreePort()}/");
            var listener = new HttpListener();
            listener.Prefixes.Add(address.AbsoluteUri);
            try
            {
                listener.Start();
                return (listener, address);
            }
            catch (HttpListenerException) when (attempt < Attempts)
            {
                listener.Close();
            }
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private async Task ServeAsync()
    {
        while (!this.stopping.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await this.listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            // each answered on its own, so that an event stream held open does not hold up the requests after it
            _ = Task.Run(() => this.AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), context.Request.Url);
        using var body = new MemoryStream();
        await context.Request.InputStream.CopyToAsync(body);
        request.Content = new ByteArrayContent(body.ToArray());

        foreach (var name in context.Request.Headers.AllKeys)
        {
            if (name is not null && !request.Headers.TryAddWithoutValidation(name, context.Request.Headers[name]))
            {
                request.Content.Headers.TryAddWithoutValidation(name, context.Request.Headers[name]);
            }
        }

        try
        {
            using var response = await this.platform.SendAsync(request, CancellationToken.None);
            context.Response.StatusCode = (int)response.StatusCode;
            if (response.Content.Headers.ContentType is { } type)
            {
                context.Response.ContentType = type.ToString();
            }

            await using var content = await response.Content.ReadAsStreamAsync();
            var buffer = new byte[8192];
            int read;
            while ((read = await content.ReadAsync(buffer, this.stopping.Token)) > 0)
            {
                await context.Response.OutputStream.WriteAsync(buffer.AsMemory(0, read), this.stopping.Token);
                await context.Response.OutputStream.FlushAsync(this.stopping.Token);
            }
        }
        catch (HttpRequestException)
        {
            // the platform is "not there": the caller sees a failure of its gateway
            context.Response.StatusCode = (int)HttpStatusCode.BadGateway;
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpListenerException or ObjectDisposedException)
        {
            // the server stopped, or the caller went, while a stream was open
        }

        try
        {
            context.Response.Close();
        }
        catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
        {
            // the listener is already closed
        }
    }
}
