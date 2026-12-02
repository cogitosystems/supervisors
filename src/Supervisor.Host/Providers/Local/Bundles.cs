using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Providers.Local;

/// <summary>
/// Where a version's bundle comes from (ADR-0342): <c>{releases}/download/{v}/gateway-{v}-{rid}.tar.gz</c>, derived from
/// the version an assignment names and this machine's runtime identifier, or <c>{folder}/gateway-{v}-{rid}.tar.gz</c>
/// when <c>--releases</c> names a folder. A download goes to <c>&lt;data&gt;/bundles/</c> under a temporary name and is
/// renamed whole, so that a download cut short is never taken for a bundle; one already there is used again. Nothing in a
/// bundle is checked here: the launcher checks its signature before anything in it runs (ADR-0282).
/// </summary>
public sealed partial class Bundles(string releases, string dataDirectory, HttpClient http, ILogger<Bundles> logger, string? rid) : IBundleSource
{
    /// <summary>The public releases of <c>cogitosystems/releases</c>, whose assets are each version's bundles.</summary>
    public const string DefaultReleases = "https://github.com/cogitosystems/releases/releases";

    /// <summary>Where <c>--releases</c> is read from configuration.</summary>
    public const string ReleasesKey = "Releases";

    /// <summary>Where bundles are, as given: an <c>http(s)</c> address or a folder.</summary>
    public string Releases => releases;

    /// <summary>This machine's runtime identifier, as a bundle is named for it, or <see langword="null"/> where there is no bundle for it.</summary>
    public string? Rid => rid;

    /// <summary>Whether bundles are read from a folder rather than downloaded.</summary>
    public bool FromFolder => !IsAddress(releases, out _);

    /// <summary>The runtime identifier of a Linux machine of <paramref name="architecture"/>: <c>linux-x64</c> or <c>linux-arm64</c>.</summary>
    public static string? RidOf(bool linux, Architecture architecture) =>
        !linux ? null : architecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            _ => null,
        };

    /// <summary>The bundle's file name for <paramref name="version"/> on this machine.</summary>
    public string FileName(string version) => $"gateway-{version}-{this.RequireRid()}.tar.gz";

    /// <summary>Where the bundle of <paramref name="version"/> is: its address, or its path in the folder.</summary>
    public string Source(string version)
    {
        RequireVersion(version);
        return IsAddress(releases, out var address)
            ? $"{address.AbsoluteUri.TrimEnd('/')}/download/{version}/{this.FileName(version)}"
            : System.IO.Path.Combine(releases, this.FileName(version));
    }

    /// <summary>
    /// The bundle of <paramref name="version"/>: the folder's file, or a download, used again while it is there.
    /// </summary>
    /// <exception cref="WorkFailedException">There is no bundle for this machine there, or it could not be downloaded.</exception>
    public Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken) => this.GetAsync(version, cancellationToken);

    /// <summary>
    /// The bundle of <paramref name="version"/>: the folder's file, or a download, used again while it is there.
    /// </summary>
    /// <exception cref="WorkFailedException">There is no bundle for this machine there, or it could not be downloaded.</exception>
    public async Task<Bundle> GetAsync(string version, CancellationToken cancellationToken)
    {
        var source = this.Source(version);
        if (this.FromFolder)
        {
            return File.Exists(source)
                ? new Bundle(System.IO.Path.GetFullPath(source), Downloaded: false)
                : throw new WorkFailedException($"There is no bundle of version {version} for this machine: {source} is not there.");
        }

        var folder = System.IO.Path.Combine(dataDirectory, "bundles");
        var path = System.IO.Path.Combine(folder, this.FileName(version));
        if (File.Exists(path))
        {
            return new Bundle(path, Downloaded: true);
        }

        Directory.CreateDirectory(folder);
        var temporary = path + ".download";
        try
        {
            using var response = await http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new WorkFailedException($"Downloading {source} answered {(int)response.StatusCode} ({response.ReasonPhrase}): there is no bundle of version {version} for this machine there.");
            }

            await using (var file = File.Create(temporary))
            {
                await response.Content.CopyToAsync(file, cancellationToken);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new WorkFailedException($"Downloading {source} failed: {exception.Message}", exception);
        }

        logger.LogInformation("Downloaded {Address}: {Bytes} bytes.", source, new FileInfo(path).Length);
        return new Bundle(path, Downloaded: true);
    }

    /// <summary>A bundle installed is not needed again: a download is deleted, and a folder's file kept.</summary>
    public Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.Downloaded && File.Exists(bundle.Path))
        {
            File.Delete(bundle.Path);
        }

        return Task.CompletedTask;
    }

    private static bool IsAddress(string value, out Uri address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address!) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);

    /// <summary>A version names a file and an address: only what a release's version holds.</summary>
    private static void RequireVersion(string version)
    {
        if (!VersionPattern().IsMatch(version))
        {
            throw new WorkFailedException($"'{version}' is not a version this supervisor can fetch a bundle of.");
        }
    }

    private string RequireRid() =>
        this.Rid ?? throw new WorkFailedException(
            $"There is no bundle for this machine ({RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}): the local provider runs harnesses on Linux, x64 or arm64.");

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$")]
    private static partial Regex VersionPattern();
}
