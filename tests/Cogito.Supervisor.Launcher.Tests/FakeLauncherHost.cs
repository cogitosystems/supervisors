namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>
/// The launcher's machine, as far as it asks: root or not, who owns each path (root, <c>0755</c>, unless a test says
/// otherwise), this machine's runtime identifier, and each Setup run, with what that Setup's file held when it ran (the
/// bundle it came from is deleted after). Files and folders are real ones, under the test's folder.
/// </summary>
internal sealed class FakeLauncherHost(string processPath) : ILauncherHost
{
    private const UnixFileMode Ordinary =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    public bool IsRoot { get; set; } = true;

    public string? ProcessPath { get; set; } = processPath;

    public string? RuntimeIdentifier { get; set; } = "linux-x64";

    /// <summary>What a path is, where a test says other than root's and <c>0755</c>.</summary>
    public Dictionary<string, FileStatus> Statuses { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, UnixFileMode> Modes { get; } = new(StringComparer.Ordinal);

    /// <summary>Each Setup run: its file, its arguments, and what its file held.</summary>
    public List<(string File, IReadOnlyList<string> Arguments, string Contents)> Runs { get; } = [];

    /// <summary>What Setup exits with.</summary>
    public int ExitCode { get; set; }

    public FileStatus? Status(string path, bool followLinks)
    {
        if (this.Statuses.TryGetValue(path, out var status))
        {
            return status;
        }

        return File.Exists(path) ? new FileStatus(0, Ordinary, FileKind.File)
            : Directory.Exists(path) ? new FileStatus(0, Ordinary, FileKind.Directory)
            : null;
    }

    public void CreateDirectory(string path, UnixFileMode mode)
    {
        Directory.CreateDirectory(path);
        this.Modes[path] = mode;
    }

    public void SetMode(string path, UnixFileMode mode) => this.Modes[path] = mode;

    public Task<int> RunAsync(string file, IReadOnlyList<string> arguments)
    {
        this.Runs.Add((file, [.. arguments], File.ReadAllText(file)));
        return Task.FromResult(this.ExitCode);
    }
}
