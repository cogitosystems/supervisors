using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SimpleExec;

namespace Build;

/// <summary>
/// The smoke run (feature 0004 R5, as amended): each variant's archive for this machine is extracted, and its
/// supervisor, given a data folder and no settings, must refuse within a minute, printing why, with exit code 2 (no key
/// source) or 1 (its provider refused its options). Either proves it starts on this machine: the runtime loaded, and the
/// program ran, read its settings and refused them as it would anywhere. Any other code, no reason, or no exit fails.
/// An archive carrying the launcher (feature 0040) has it run with no target too, which must refuse with exit code 2 and
/// its usage: it started here, and asks for nothing to say how it is run.
/// </summary>
internal static class Smoke
{
    // SupervisorProgram.NoStoreKey: it reached its key source and found none named
    private const int NoKeySource = 2;

    // SupervisorProgram.BadArgument: its provider, which checks its options before the key source, refused them
    private const int ProviderRefused = 1;

    // the launcher's refusal, with no target, of a run it can't make, and how its usage starts
    private const int LauncherRefused = 2;

    private const string LauncherUsage = "Usage: cogito-launcher <target>";

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    public static async Task RunAsync(string root, string artifacts, IReadOnlyList<Variant> variants)
    {
        foreach (var variant in variants)
        {
            await RunAsync(root, artifacts, variant);
        }
    }

    private static async Task RunAsync(string root, string artifacts, Variant variant)
    {
        var rid = ThisMachine();
        var archive = Archive.PathOf(artifacts, variant, Archive.VersionOf(root, variant), rid);
        if (!File.Exists(archive))
        {
            throw new BuildException($"There is no {archive}: the target archive writes it.");
        }

        var work = Path.Join(artifacts, "smoke", variant.Name);
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        var folder = Path.Join(work, "supervisor");
        var data = Path.Join(work, "data");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(data);
        await using (var input = File.OpenRead(archive))
        await using (var gzip = new GZipStream(input, CompressionMode.Decompress))
        {
            await TarFile.ExtractToDirectoryAsync(gzip, folder, overwriteFiles: false);
        }

        Console.WriteLine($"Extracted {archive} into {folder}");

        using var limit = new CancellationTokenSource(Limit);
        var exitCode = -1;
        string output, error;
        try
        {
            (output, error) = await Command.ReadAsync(
                Path.Join(folder, Archive.Program),
                ["--data", data],
                configureEnvironment: environment =>
                {
                    // nothing may name a key source or a connection but the command line, which names neither
                    foreach (var name in environment.Keys.Where(IsSetting).ToList())
                    {
                        environment.Remove(name);
                    }
                },
                handleExitCode: code =>
                {
                    exitCode = code;
                    return true;
                },
                ct: limit.Token);
        }
        catch (OperationCanceledException)
        {
            throw new BuildException($"The {variant.Name} supervisor on {rid} did not exit within {Limit.TotalSeconds} s with no settings.");
        }

        var printed = $"{output}{error}".Trim();
        var verdict = VerdictOf(exitCode, printed)
            ?? throw new BuildException(
                printed.Length == 0
                    ? $"The {variant.Name} supervisor on {rid} exited {exitCode} with no settings and printed nothing: a supervisor that started and refused says why."
                    : $"The {variant.Name} supervisor on {rid} exited {exitCode} with no settings, not {NoKeySource} (no key source) or {ProviderRefused} (its provider refused its options):\n{printed}");

        Console.WriteLine($"The {variant.Name} supervisor on {rid} started: {verdict}\n{printed}");
    }

    /// <summary>
    /// What a supervisor's exit with no settings proves, or null when it proves no start: it must have printed why it
    /// refused, and exited <see cref="NoKeySource"/> or <see cref="ProviderRefused"/>.
    /// </summary>
    internal static string? VerdictOf(int exitCode, string printed) =>
        printed.Length == 0
            ? null
            : exitCode switch
            {
                NoKeySource => $"it refused with exit code {exitCode}, no key source, so it ran and read its settings, which name none.",
                ProviderRefused => $"it refused with exit code {exitCode}, its provider refusing its options, so it ran and read its settings, which its provider checks before the key source.",
                _ => null,
            };

    private static bool IsSetting(string name) =>
        name.Equals("KeySource", StringComparison.OrdinalIgnoreCase)
        || name.Equals("KeySourceUri", StringComparison.OrdinalIgnoreCase)
        || name.Equals("StoreKey", StringComparison.OrdinalIgnoreCase)
        || name.Equals("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Connection__", StringComparison.OrdinalIgnoreCase);

    private static string ThisMachine() =>
        OperatingSystem.IsLinux()
            ? RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "linux-x64",
                Architecture.Arm64 => "linux-arm64",
                var other => throw new BuildException($"There is no supervisor archive for Linux on {other}, only {string.Join(" and ", Archive.Rids)}."),
            }
            : throw new BuildException($"smoke runs where an archive runs: Linux, {string.Join(" or ", Archive.Rids)}.");
}
