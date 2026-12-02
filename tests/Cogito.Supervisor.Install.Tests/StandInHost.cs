using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Install.Tests;

/// <summary>
/// The download host as the installer sees it (ADR-0016): files served by path under its address, <c>404</c> for any
/// other, on a port of its own on the loopback, which the installer's container shares (<c>--network host</c>).
/// </summary>
public sealed class StandInHost : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, byte[]> files = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> requested = new();
    private readonly WebApplication app;

    private StandInHost(WebApplication app)
    {
        this.app = app;
    }

    /// <summary>Its address, with no '/' at its end, as the installer is given it.</summary>
    public string Address { get; private set; } = null!;

    /// <summary>The paths asked for, in order.</summary>
    public IReadOnlyList<string> Requested => [.. this.requested];

    public static async Task<StandInHost> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var host = new StandInHost(builder.Build());
        host.app.MapGet("/{**path}", (string path) =>
        {
            host.requested.Enqueue(path);
            return host.files.TryGetValue(path, out var contents)
                ? Results.Bytes(contents, "application/octet-stream")
                : Results.NotFound();
        });

        await host.app.StartAsync();
        host.Address = host.app.Urls.Single().TrimEnd('/');
        return host;
    }

    /// <summary>Serves <paramref name="contents"/> at <paramref name="path"/>, relative to its address.</summary>
    public void Serve(string path, byte[] contents) => this.files[path] = contents;

    public async ValueTask DisposeAsync()
    {
        await this.app.StopAsync();
        await this.app.DisposeAsync();
    }
}
