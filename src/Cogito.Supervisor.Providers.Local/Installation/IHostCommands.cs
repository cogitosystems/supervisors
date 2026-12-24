namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>What a command answered: its exit code, and what it wrote to standard output and standard error.</summary>
internal sealed record CommandResult(int ExitCode, string Output)
{
    /// <summary>The exit code reported for a program that is not on the path, as a shell reports it.</summary>
    public const int NotFound = 127;

    public bool Succeeded => this.ExitCode == 0;
}

/// <summary>
/// The machine as the installer sees it (ADR-0264): the commands it runs, who it runs as, its console, and the files
/// it writes outside the data folder. The tests install against a fake of it.
/// </summary>
internal interface IHostCommands
{
    bool IsLinux { get; }

    bool IsRoot { get; }

    /// <summary>Whether standard input is something other than a console: a pipe, a file, or nothing.</summary>
    bool IsInputRedirected { get; }

    /// <summary>The path of the supervisor's own executable, which the unit starts.</summary>
    string ProcessPath { get; }

    /// <summary>
    /// Runs <paramref name="file"/> and waits for it. <paramref name="standardInput"/> is written to its standard input,
    /// which is then closed: it is how a key reaches a program without being an argument.
    /// </summary>
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, string? standardInput = null);

    /// <summary>A line from standard input, or <see langword="null"/> at its end.</summary>
    string? ReadLine();

    // the controlling terminal, /dev/tty, whatever standard input is (ADR-0102); null when there is none
    ITerminal? OpenTerminal();

    bool FileExists(string path);

    string ReadFile(string path);

    void WriteFile(string path, string contents, UnixFileMode mode);

    void DeleteFile(string path);

    /// <summary>Copies a file, which is then <paramref name="mode"/> whatever the umask.</summary>
    void CopyFile(string from, string to, UnixFileMode mode);

    /// <summary>Renames a file, replacing one already at <paramref name="to"/>.</summary>
    void MoveFile(string from, string to);

    bool DirectoryExists(string path);

    /// <summary>The folders directly in <paramref name="path"/>, by their full paths; none when it is not there.</summary>
    IReadOnlyList<string> DirectoriesIn(string path);

    void CreateDirectory(string path, UnixFileMode mode);

    void DeleteDirectory(string path);
}

// a question asked and answered at the person's terminal
internal interface ITerminal : IDisposable
{
    void Write(string text);

    // a line answered, or null at its end
    string? ReadLine();
}
