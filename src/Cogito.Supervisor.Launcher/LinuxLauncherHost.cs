using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cogito.Supervisor.Launcher;

/// <summary>The launcher's machine: Linux, root by sudo.</summary>
internal sealed partial class LinuxLauncherHost : ILauncherHost
{
    // statx(2): its struct is the same on every architecture, so its fields are read by offset
    private const int AtFdCwd = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxType = 0x1;
    private const uint StatxMode = 0x2;
    private const uint StatxUid = 0x8;
    private const int StatxSize = 256;
    private const int UidOffset = 20;
    private const int ModeOffset = 28;
    private const int NoEntry = 2;

    private const int TypeMask = 0xF000;
    private const int RegularFile = 0x8000;
    private const int Directory = 0x4000;
    private const int SymbolicLink = 0xA000;

    public bool IsRoot => Environment.IsPrivilegedProcess;

    public string? ProcessPath => Environment.ProcessPath;

    public string? RuntimeIdentifier =>
        !OperatingSystem.IsLinux() ? null : RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            _ => null,
        };

    public FileStatus? Status(string path, bool followLinks)
    {
        var buffer = new byte[StatxSize];
        if (Statx(AtFdCwd, path, followLinks ? 0 : AtSymlinkNoFollow, StatxType | StatxMode | StatxUid, buffer) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error == NoEntry
                ? null
                : throw new IOException($"{path} could not be read: statx failed with error {error} ({Marshal.GetPInvokeErrorMessage(error)}).");
        }

        var owner = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(UidOffset));
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(ModeOffset));
        var kind = (mode & TypeMask) switch
        {
            RegularFile => FileKind.File,
            Directory => FileKind.Directory,
            SymbolicLink => FileKind.Link,
            _ => FileKind.Other,
        };

        return new FileStatus(owner, (UnixFileMode)(mode & 0xFFF), kind);
    }

    public void CreateDirectory(string path, UnixFileMode mode)
    {
        System.IO.Directory.CreateDirectory(path);
        this.SetMode(path, mode);
    }

    // a mode is Unix's: where there is none, the run is refused before anything is written (it isn't root)
    public void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    public async Task<int> RunAsync(string file, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = "/" };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{file} could not be started.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, byte[] buffer);
}
