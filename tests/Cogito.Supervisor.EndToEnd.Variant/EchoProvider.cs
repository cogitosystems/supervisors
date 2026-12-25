using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cogito.Supervisor.Bundles;
using Cogito.Supervisor.Providers;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.EndToEnd.Variant;

/// <summary>
/// The provider <c>echo-test</c> (#5, D2): each harness assigned it runs on this machine, from the bundle its assignment
/// names, as two processes of its own, the gateway and the runtime, in <c>{folder}/{harness}/</c>:
/// <list type="bullet">
/// <item><c>versions/{version}/</c>: the version's bundle, downloaded, its SHA-256 and signature checked, extracted;</item>
/// <item><c>data/</c>: the gateway's data folder, connected once with the harness's connection key on standard input;</item>
/// <item><c>version</c>: the version it runs; <c>connected</c>: that it holds its identity;</item>
/// <item><c>gateway.pid</c>, <c>runtime.pid</c>, <c>runtime.sock</c>: its processes, detached, which outlive the supervisor.</item>
/// </list>
/// Every action reads what the folder holds and decides from it, so that repeating one is safe.
/// </summary>
internal sealed class EchoProvider(string folder, HttpClient http, string? heartbeatInterval, ILogger<EchoProvider> logger) : IHarnessProvider
{
    public const string Name = "echo-test";

    /// <summary>The one type it offers, which its environment's one size is.</summary>
    public const string Type = "echo";

    private const string Writable = "harnesses-folder";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(2);

    public string Kind => Name;

    /// <summary>This machine's runtime identifier, as a release's bundles name it.</summary>
    public static string Rid =>
        (OperatingSystem.IsWindows() ? "win" : "linux") + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-arm64" : "-x64");

    public async Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = this.HarnessOf(work);
        var version = RequireVersion(work);
        var root = await this.FetchAsync(work, harness, version, cancellationToken);

        if (!harness.Connected)
        {
            // a harness with no identity here is given a new key, which retires any it had elsewhere (ADR-0298)
            await work.ReportAsync(WorkPhases.Provisioning, "Connecting the gateway.", cancellationToken: cancellationToken);
            var key = await work.GetConnectionKeyAsync(cancellationToken);
            await ConnectAsync(harness, root, key, cancellationToken);
        }

        await this.LeaveAsync(work, harness, version, cancellationToken);
    }

    public async Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = this.RequireConnected(work);
        var version = RequireVersion(work);
        await this.FetchAsync(work, harness, version, cancellationToken);
        await this.LeaveAsync(work, harness, version, cancellationToken);
    }

    public async Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = this.RequireConnected(work);
        await harness.StopAsync(cancellationToken);
        await this.StartAsync(work, harness, cancellationToken);
    }

    public async Task StopAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = this.RequireConnected(work);
        await harness.StopAsync(cancellationToken);
        await work.ReportAsync(WorkPhases.Stopped, "The gateway is stopped.", cancellationToken: cancellationToken);
    }

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.StartAsync(work, this.RequireConnected(work), cancellationToken);

    public async Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = this.HarnessOf(work);
        if (!Directory.Exists(harness.Folder))
        {
            await work.ReportAsync(WorkPhases.Gone, $"Nothing of harness {work.Assignment.Harness} is on this machine.", cancellationToken: cancellationToken);
            return;
        }

        await work.ReportAsync(WorkPhases.Removing, "Stopping the gateway and deleting its folder.", cancellationToken: cancellationToken);
        await harness.StopAsync(cancellationToken);
        Directory.Delete(harness.Folder, recursive: true);
        await work.ReportAsync(WorkPhases.Gone, "The gateway and its data are removed.", cancellationToken: cancellationToken);
    }

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken)
    {
        PreflightCheck check;
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Join(folder, $".probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            check = PreflightCheck.Passed(Writable, $"{folder} can be written.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            check = PreflightCheck.Failed(Writable, $"{folder} cannot be written ({exception.Message}): give the supervisor a folder of its own with --harnesses.");
        }

        return Task.FromResult<IReadOnlyList<PreflightCheck>>([check]);
    }

    /// <summary>The location of the echo environment in <paramref name="region"/> (ADR-0065), which the stand-in's tests know too.</summary>
    public static string LocationOf(string region) => Locations.OfScope(Name, "stand-in", region);

    public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        Task.FromResult(LocationOf(environment.Region ?? "echo"));

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        var specification = new SizeSpecification(
            Environment.ProcessorCount,
            (int)Math.Max(1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)),
            (int)(drive.TotalSize / (1024L * 1024 * 1024)),
            (int)(drive.AvailableFreeSpace / (1024L * 1024 * 1024)),
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64",
            RuntimeInformation.OSDescription is { Length: > 128 } described ? described[..128] : RuntimeInformation.OSDescription);

        return Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType(Type, specification, "Echo")]);
    }

    private static string RequireVersion(IWorkReporter work) =>
        work.Assignment.Version is { Length: > 0 } version
            ? version
            : throw new WorkFailedException("No version is current: the harness is deployed at the version its platform makes current.");

    /// <summary>Connects the gateway's data folder as the harness, its key on the gateway's standard input alone.</summary>
    private static async Task ConnectAsync(EchoHarness harness, string root, string key, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(BundleLayout.Read(root).GatewayExecutable)
        {
            WorkingDirectory = Path.Join(root, BundleLayout.GatewayFolder),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in (string[])["connect", "--data", harness.Data, "--key", "-", "--key-source", "cogito2"])
        {
            start.ArgumentList.Add(argument);
        }

        // the gateway's connect is a step of the attempt, as Setup's install is elsewhere (feature 0087): its key on
        // standard input, never recorded
        var startedAt = Steps.Now;
        var arguments = StepOutput.Arguments([.. start.ArgumentList.Skip(1)]);
        using var process = Process.Start(start) ?? throw new WorkFailedException("The gateway's connect did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.WriteLineAsync(key.AsMemory(), cancellationToken);
        process.StandardInput.Close();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ConnectTimeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            Steps.Record(new StepEntry(Steps.Program, "gateway connect", arguments, startedAt, Steps.Now, Steps.TimedOut, null, null, false));
            throw new WorkFailedException($"The gateway's connect did not finish within {ConnectTimeout.TotalMinutes:0} minutes.");
        }

        var written = $"{await output}{await error}";
        Steps.Record(new StepEntry(
            Steps.Program, "gateway connect", arguments, startedAt, Steps.Now, process.ExitCode == 0 ? Steps.Done : Steps.Failed, process.ExitCode, written, false));
        if (process.ExitCode != 0)
        {
            var said = $"{await output}\n{await error}".Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
            throw new WorkFailedException($"The gateway's connect exited with code {process.ExitCode}: {said} ({ConnectExitCodes.Meaning(process.ExitCode)})");
        }

        File.WriteAllText(harness.ConnectedFile, string.Empty);
    }

    private EchoHarness HarnessOf(IWorkReporter work)
    {
        // the harness's id becomes a folder's name, so it is held to what an id is
        if (!Guid.TryParse(work.Assignment.Harness, out var id))
        {
            throw new WorkFailedException($"'{work.Assignment.Harness}' is not a harness's id.");
        }

        return new EchoHarness(Path.Join(folder, id.ToString("N")), heartbeatInterval);
    }

    private EchoHarness RequireConnected(IWorkReporter work)
    {
        var harness = this.HarnessOf(work);
        return harness.Connected && harness.Version is not null
            ? harness
            : throw new WorkFailedException($"Harness {work.Assignment.Harness} is not deployed on this machine.");
    }

    /// <summary>The folder of the version's bundle, downloaded, checked and extracted when it is not here already.</summary>
    private async Task<string> FetchAsync(IWorkReporter work, EchoHarness harness, string version, CancellationToken cancellationToken)
    {
        var root = harness.VersionFolder(version);
        if (Directory.Exists(root))
        {
            // moved into place only once it was checked
            return root;
        }

        var bundle = work.Assignment.Bundles?.FirstOrDefault(bundle => bundle.Rid == Rid)
            ?? throw new WorkFailedException($"Version {version} has no bundle for {Rid}.");

        await work.ReportAsync(WorkPhases.Provisioning, $"Downloading {version}.", cancellationToken: cancellationToken);

        var versions = Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(versions);
        var archive = root + ".tar.gz";
        var partial = root + ".partial";
        try
        {
            await this.DownloadAsync(bundle.Address, archive, version, cancellationToken);

            await using (var stream = File.OpenRead(archive))
            {
                var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
                if (!string.Equals(sha256, bundle.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WorkFailedException($"The bundle of {version} for {Rid} is not the one assigned: its SHA-256 is {sha256}, not {bundle.Sha256}.");
                }
            }

            if (Directory.Exists(partial))
            {
                Directory.Delete(partial, recursive: true);
            }

            Directory.CreateDirectory(partial);
            await using (var stream = File.OpenRead(archive))
            await using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            {
                await TarFile.ExtractToDirectoryAsync(gzip, partial, overwriteFiles: false, cancellationToken);
            }

            // nothing in it runs until it is Cogito's, every file as signed (ADR-0007)
            try
            {
                var key = SignatureVerifier.Default.Verify(partial);
                BundleLayout.Read(partial);
                logger.LogInformation("The bundle of {Version} for {Rid} is signed by {Key}.", version, Rid, key);
            }
            catch (BundleException exception)
            {
                throw new WorkFailedException($"The bundle of {version} for {Rid} was refused: {exception.Message}", exception);
            }

            Directory.Move(partial, root);
            return root;
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(partial))
            {
                Directory.Delete(partial, recursive: true);
            }
        }
    }

    private async Task DownloadAsync(string address, string path, string version, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new WorkFailedException(
                    $"The bundle of {version} for {Rid} could not be downloaded from {address}: it answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            await using var file = File.Create(path);
            await response.Content.CopyToAsync(file, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new WorkFailedException($"The bundle of {version} for {Rid} could not be downloaded from {address}: {exception.Message}", exception);
        }
    }

    /// <summary>Leaves the harness at the version as its target says: running (the default), or stopped for a disabled harness.</summary>
    private async Task LeaveAsync(IWorkReporter work, EchoHarness harness, string version, CancellationToken cancellationToken)
    {
        harness.Version = version;
        if (work.Assignment.Target?.Run == "stopped")
        {
            await harness.StopAsync(cancellationToken);
            await work.ReportAsync(WorkPhases.Stopped, $"The gateway is at version {version}, and stopped.", cancellationToken: cancellationToken);
            return;
        }

        await this.StartAsync(work, harness, cancellationToken);
    }

    private async Task StartAsync(IWorkReporter work, EchoHarness harness, CancellationToken cancellationToken)
    {
        var startedAt = Steps.Now;
        var started = await harness.StartAsync(cancellationToken);
        Steps.Record(new StepEntry(Steps.Program, "gateway start", null, startedAt, Steps.Now, Steps.Done, 0, started ? "started" : "running already", false));
        logger.LogInformation("Harness {Harness}'s gateway {Was} at version {Version}.", work.Assignment.Harness, started ? "was started" : "runs already", harness.Version);
        await work.ReportAsync(WorkPhases.Started, $"The gateway is started at version {harness.Version}.", cancellationToken: cancellationToken);
    }
}
