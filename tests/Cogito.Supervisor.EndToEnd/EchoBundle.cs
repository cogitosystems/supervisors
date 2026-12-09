using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>
/// The published echo release the suite deploys (#5, R3): echo 1.0.0, cogito2's gateway 0.6.0 and its echo runtime,
/// signed with the bundle key Setup and <c>Cogito.Supervisor.Bundles</c> hold. It is downloaded for this machine once,
/// pinned by the SHA-256 its index gives, into <c>artifacts/echo/</c>. A newer echo is taken by changing the pin.
/// </summary>
internal static class EchoBundle
{
    public const string Version = "1.0.0";

    private const string Downloads = "https://downloads.cogito2.ai/harness/";

    // https://downloads.cogito2.ai/harness/index.json, echo 1.0.0
    private static readonly Dictionary<string, string> Pins = new(StringComparer.Ordinal)
    {
        ["linux-x64"] = "55e31067e2c6deafd590e33bcec20c6e9ee7913a6ea7116b8e4dc31f5d8df6d1",
        ["linux-arm64"] = "9f5f89784c9d1034e712191751dabf0623e16cc2b3f8ea612d947c0ba5c2de14",
        ["win-x64"] = "d9d7e4972e44607b6776989f97a0f987e439949412f9d7d329bf3b565ee3edc3",
    };

    private const int Attempts = 3;

    private static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AttemptWithin = TimeSpan.FromMinutes(5);

    // the attempts' deadlines are the download's; the client's own would stop at the headers
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly Lazy<Task<string>> Downloaded = new(DownloadAsync);

    /// <summary>This machine's runtime identifier, as the release names its bundles.</summary>
    public static string Rid =>
        (OperatingSystem.IsWindows() ? "win" : "linux") + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-arm64" : "-x64");

    /// <summary>The pinned bundle's SHA-256 for this machine.</summary>
    public static string Sha256 => Pins[Rid];

    /// <summary>The pinned bundle for this machine, downloaded the first time it's asked for.</summary>
    public static Task<string> PathAsync() => Downloaded.Value;

    /// <summary>
    /// The bundle with one file changed and <c>SHA256SUMS</c> changed to match it, as someone would who changed a bundle
    /// but couldn't sign it, written to <paramref name="path"/>; answers its SHA-256.
    /// </summary>
    public static async Task<string> TamperAsync(string path)
    {
        const string changed = "gateway/appsettings.json";
        var replacement = "{}"u8.ToArray();
        var replacementSum = Convert.ToHexStringLower(SHA256.HashData(replacement));

        await using (var source = File.OpenRead(await PathAsync()))
        await using (var unzipped = new GZipStream(source, CompressionMode.Decompress))
        await using (var target = File.Create(path))
        await using (var zipped = new GZipStream(target, CompressionLevel.Fastest))
        {
            var reader = new TarReader(unzipped);
            await using var writer = new TarWriter(zipped);
            // each copied, so that the writer knows its length
            while (await reader.GetNextEntryAsync(copyData: true) is { } entry)
            {
                var name = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
                if (name == changed)
                {
                    entry.DataStream = new MemoryStream(replacement);
                }
                else if (name == "SHA256SUMS")
                {
                    using var sums = new StreamReader(entry.DataStream!);
                    var lines = (await sums.ReadToEndAsync()).Split('\n')
                        .Select(line => line.EndsWith("  " + changed, StringComparison.Ordinal) ? $"{replacementSum}  {changed}" : line);
                    entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
                }

                await writer.WriteEntryAsync(entry);
            }
        }

        await using var written = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(written));
    }

    private static async Task<string> DownloadAsync()
    {
        var folder = Path.Join(Repository.Root, "artifacts", "echo");
        Directory.CreateDirectory(folder);
        var name = $"echo-{Version}-{Rid}.tar.gz";
        var path = Path.Join(folder, name);
        if (File.Exists(path) && await Sha256Of(path) == Sha256)
        {
            return path;
        }

        var partial = path + ".partial";
        var uri = new Uri($"{Downloads}echo/{Version}/{name}");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(uri, partial);
                break;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException)
            {
                // a transfer that stalls is abandoned and tried again, rather than waited on forever (#56)
                if (attempt == Attempts)
                {
                    throw new InvalidOperationException($"{uri} could not be downloaded in {Attempts} attempts.", exception);
                }

                Console.Error.WriteLine($"{uri}: attempt {attempt} of {Attempts} failed, trying again: {exception.Message}");
            }
        }

        var sha256 = await Sha256Of(partial);
        if (sha256 != Sha256)
        {
            File.Delete(partial);
            throw new InvalidOperationException($"{Downloads}echo/{Version}/{name} is not the pinned bundle: its SHA-256 is {sha256}, not {Sha256}.");
        }

        File.Move(partial, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// One attempt at the download into <paramref name="partial"/>. An attempt is abandoned when nothing arrives for
    /// <see cref="StallAfter"/>, or when the whole of it takes longer than <see cref="AttemptWithin"/>:
    /// <see cref="HttpClient.Timeout"/> would not do, since it stops at the response's headers and a body that stalls
    /// would be waited on forever (#56).
    /// </summary>
    private static async Task DownloadOnceAsync(Uri uri, string partial)
    {
        using var within = new CancellationTokenSource(AttemptWithin);
        using var stalled = new CancellationTokenSource(StallAfter);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(within.Token, stalled.Token);
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, either.Token);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(either.Token);
            await using var file = File.Create(partial);
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, either.Token)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), either.Token);
                stalled.CancelAfter(StallAfter);
            }
        }
        catch (OperationCanceledException) when (stalled.IsCancellationRequested)
        {
            throw new TimeoutException($"{uri} sent nothing for {StallAfter.TotalSeconds:0}s.");
        }
        catch (OperationCanceledException) when (within.IsCancellationRequested)
        {
            throw new TimeoutException($"{uri} was not downloaded within {AttemptWithin.TotalMinutes:0} minutes.");
        }
    }

    private static async Task<string> Sha256Of(string path)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file));
    }
}

/// <summary>Where the repository is, and where the suite's variant was built to.</summary>
internal static class Repository
{
    /// <summary>The repository's root: the nearest folder above the suite that holds <c>Supervisors.slnx</c>.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>The variant the suite runs, as its project's build wrote it.</summary>
    public static string Variant { get; } = Path.GetFullPath(
        typeof(Repository).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "Variant").Value!);

    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Join(folder.FullName, "Supervisors.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Supervisors.slnx is in no folder above the suite: run it from the repository.");
    }
}
