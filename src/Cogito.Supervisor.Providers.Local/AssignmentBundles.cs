using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Bundles;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// The assignment's bundle for this machine (ADR-0019): the one of its release's bundles whose runtime identifier is this
/// machine's, downloaded from the address the assignment names to <c>&lt;data&gt;/bundles/&lt;sha256&gt;.tar.gz.part</c>,
/// its SHA-256 checked against the assignment's, then renamed to <c>&lt;sha256&gt;.tar.gz</c>, so that a download cut
/// short or not the one assigned is never given to Setup. Its manifest is then read from it, nothing extracted or run, for
/// the launcher contracts its Setup speaks (ADR-0062). The launcher checks its signature before anything in it runs
/// (ADR-0061, cogito2 ADR-0282). Once Setup has installed or upgraded from it, it is deleted, with anything else in the
/// folder (#7, D3).
/// </summary>
public sealed partial class AssignmentBundles(string dataDirectory, HttpClient http, ILogger<AssignmentBundles> logger, string? rid) : IBundleSource
{
    /// <summary>This machine's runtime identifier, as a release names its bundles, or <see langword="null"/> where <c>local</c> runs none.</summary>
    public string? Rid => rid;

    /// <summary>Where bundles are downloaded to.</summary>
    public string Folder => Path.Combine(dataDirectory, "bundles");

    /// <summary>The runtime identifier of a Linux machine of <paramref name="architecture"/>: <c>linux-x64</c> or <c>linux-arm64</c>.</summary>
    public static string? RidOf(bool linux, Architecture architecture) =>
        !linux ? null : architecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            _ => null,
        };

    /// <summary>The assignment's bundle for this machine, downloaded and its SHA-256 checked.</summary>
    /// <exception cref="WorkFailedException">
    /// The release has no bundle for this machine, its download failed, or what was downloaded is not the bundle assigned;
    /// nothing is left of it.
    /// </exception>
    public async Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var release = $"{work.Assignment.Runtime ?? "The release"} {version}";
        var machine = rid ?? throw new WorkFailedException(
            $"{release} cannot run on this machine ({RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}): the local provider runs harnesses on Linux, x64 or arm64.");

        var assigned = work.Assignment.Bundles?.FirstOrDefault(bundle => bundle.Rid == machine)
            ?? throw new WorkFailedException($"{release} has no bundle for {machine}.");
        if (!Uri.TryCreate(assigned.Address, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            throw new WorkFailedException($"{release}'s bundle for {machine} has no address to download it from: '{assigned.Address}'.");
        }

        var expected = assigned.Sha256?.ToLowerInvariant() ?? string.Empty;
        if (!Sha256Pattern().IsMatch(expected))
        {
            throw new WorkFailedException($"{release}'s bundle for {machine} has no SHA-256 to check it by: '{assigned.Sha256}'.");
        }

        Directory.CreateDirectory(this.Folder);
        var path = Path.Combine(this.Folder, $"{expected}.tar.gz");
        var partial = path + ".part";
        try
        {
            string actual;
            using (var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new WorkFailedException(
                        $"{release}'s bundle for {machine} could not be downloaded: {address.AbsoluteUri} answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
                }

                await using var file = File.Create(partial);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (actual != expected)
            {
                throw new WorkFailedException(
                    $"{release}'s bundle for {machine}, downloaded from {address.AbsoluteUri}, is not the one assigned: its SHA-256 is {actual}, not {expected}.");
            }

            File.Move(partial, path, overwrite: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Delete(partial);
            throw new WorkFailedException($"{release}'s bundle for {machine} could not be downloaded from {address.AbsoluteUri}: {exception.Message}", exception);
        }
        catch
        {
            Delete(partial);
            throw;
        }

        logger.LogInformation("Downloaded {Release}'s bundle for {Rid} from {Address}: {Bytes} bytes, SHA-256 {Sha256}.", release, machine, address.AbsoluteUri, new FileInfo(path).Length, expected);
        return new Bundle(path, this.LauncherContractsOf(release, path));
    }

    // What the bundle's manifest says its Setup speaks; none when it says nothing readable, as a bundle before the field:
    // the launcher refuses a bundle that isn't one, by its signature, before anything in it runs
    private IReadOnlyList<string>? LauncherContractsOf(string release, string path)
    {
        try
        {
            var contracts = BundleArchive.ReadManifest(path)?.LauncherContracts;
            logger.LogDebug(
                "{Release}'s Setup speaks launcher contract {Contracts}.", release, contracts is null ? "unstated" : string.Join(", ", contracts));
            return contracts;
        }
        catch (Exception exception) when (exception is BundleException or IOException)
        {
            logger.LogWarning("{Release}'s bundle's manifest could not be read: {Reason} The launcher checks the bundle before anything in it runs.", release, exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Once Setup has installed or upgraded from a bundle, whether it succeeded or not, the folder is emptied: the bundle,
    /// and whatever an earlier attempt or version left. <c>local</c> holds one harness, so this is the one deploy under way.
    /// </summary>
    public Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (Directory.Exists(this.Folder))
        {
            foreach (var entry in new DirectoryInfo(this.Folder).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }

        return Task.CompletedTask;
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // the next deploy's InstalledAsync empties the folder
        }
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();
}
