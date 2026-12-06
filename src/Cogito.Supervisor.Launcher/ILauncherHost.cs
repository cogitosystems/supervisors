namespace Cogito.Supervisor.Launcher;

/// <summary>What a path on the machine is.</summary>
internal enum FileKind
{
    File,
    Directory,
    Link,
    Other,
}

/// <summary>A path's owner (a user id, root's <c>0</c>), its permissions, and what it is.</summary>
internal readonly record struct FileStatus(uint Owner, UnixFileMode Mode, FileKind Kind);

/// <summary>
/// The machine as the launcher sees it: who it runs as and where, who owns a path, the modes it sets, and the Setup it
/// runs. The launcher's own files are read and written with <see cref="System.IO"/>; the tests fake the rest.
/// </summary>
internal interface ILauncherHost
{
    /// <summary>Whether it runs as root.</summary>
    bool IsRoot { get; }

    /// <summary>The launcher's own file.</summary>
    string? ProcessPath { get; }

    /// <summary>This machine's runtime identifier, as bundles are built for it (<c>linux-x64</c>), or <see langword="null"/> where none is.</summary>
    string? RuntimeIdentifier { get; }

    /// <summary>The path's owner, permissions and kind, or <see langword="null"/> when there is nothing there.</summary>
    /// <param name="followLinks">Whether a link is read as what it points at, or as itself.</param>
    FileStatus? Status(string path, bool followLinks);

    /// <summary>Makes the folder, and any above it, and gives it <paramref name="mode"/> whatever the umask.</summary>
    void CreateDirectory(string path, UnixFileMode mode);

    /// <summary>Gives the path <paramref name="mode"/>.</summary>
    void SetMode(string path, UnixFileMode mode);

    /// <summary>
    /// Runs <paramref name="file"/> with <paramref name="arguments"/>, its standard input, output and error the launcher's
    /// own, and answers its exit code: what it reads and writes passes through and is never seen here.
    /// </summary>
    Task<int> RunAsync(string file, IReadOnlyList<string> arguments);
}
