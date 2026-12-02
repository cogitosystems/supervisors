using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// The versions it releases, each a bundle for this machine served from a file at a loopback address, as a release's
/// bundles are served from its downloads (cogito2 ADR-0454); or answered <c>404</c>, for a bundle that isn't there.
/// </summary>
public sealed partial class StandInPlatform
{
    private readonly ConcurrentDictionary<string, (string Name, string? Path, string Sha256)> releases = new(StringComparer.Ordinal);

    /// <summary>
    /// Releases <paramref name="version"/>: its assignments name the bundle at <paramref name="path"/> with
    /// <paramref name="sha256"/>, served at an address of its own; with no path, the address answers <c>404</c>.
    /// </summary>
    public void Release(string version, string? path, string sha256) =>
        this.releases[version] = ($"echo-{version}-{EchoBundle.Rid}.tar.gz", path, sha256);

    private (string Address, string Sha256)? ReleaseOf(string version) =>
        this.releases.TryGetValue(version, out var release) ? (new Uri(this.Address, $"bundles/{release.Name}").AbsoluteUri, release.Sha256) : null;

    private async Task ServeBundleAsync(HttpContext context, string name)
    {
        if (this.releases.Values.FirstOrDefault(release => release.Name == name) is { Path: { } path })
        {
            this.received.Enqueue(new Received("bundles", name, "bundle", null, null, StatusCodes.Status200OK, DateTimeOffset.UtcNow));
            context.Response.ContentType = "application/gzip";
            await context.Response.SendFileAsync(path, context.RequestAborted);
            return;
        }

        this.received.Enqueue(new Received("bundles", name, "bundle", null, null, StatusCodes.Status404NotFound, DateTimeOffset.UtcNow));
        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }
}
