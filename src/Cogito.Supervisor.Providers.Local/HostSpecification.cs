using System.Runtime.InteropServices;

namespace Cogito.Supervisor.Providers.Local;

// The machine the supervisor runs on, as a machine-bound provider offers it (R2): its logical processors, its memory,
// the data folder's volume total and free, its architecture and its operating system.
public static class HostSpecification
{
    private const long Mebibyte = 1024L * 1024;

    private const long Gibibyte = Mebibyte * 1024;

    public static SizeSpecification Read(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        int disk;
        int? free;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dataDirectory)) ?? dataDirectory);
            disk = (int)(drive.TotalSize / Gibibyte);
            free = (int)(drive.AvailableFreeSpace / Gibibyte);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            disk = 0;
            free = null;
        }

        return new SizeSpecification(
            System.Environment.ProcessorCount,
            (int)Math.Max(1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / Mebibyte),
            disk,
            free,
            ArchitectureOf(RuntimeInformation.OSArchitecture),
            RuntimeInformation.OSDescription);
    }

    // The architecture as the platform names it: x64 or arm64; any other is its own name, which the platform refuses.
    public static string ArchitectureOf(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => architecture.ToString().ToLowerInvariant(),
        };
}
