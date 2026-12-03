using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SimpleExec;

namespace Build;

/// <summary>
/// The smoke run (feature 0004 R5): each variant's archive for this machine is extracted, and its supervisor, given a
/// data folder and no key source, must refuse with exit code 2 within a minute, which proves it starts on this machine.
/// </summary>
internal static class Smoke
{
    private const int NoKeySource = 2;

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
            throw new BuildException($"The {variant.Name} supervisor on {rid} did not exit within {Limit.TotalSeconds} s with no key source.");
        }

        if (exitCode != NoKeySource)
        {
            throw new BuildException($"The {variant.Name} supervisor on {rid} exited {exitCode} with no key source, not {NoKeySource}:\n{output}{error}");
        }

        Console.WriteLine($"The {variant.Name} supervisor on {rid} started and refused with exit code {exitCode}: no key source.");
    }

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
