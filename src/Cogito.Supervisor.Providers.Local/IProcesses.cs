namespace Cogito.Supervisor.Providers.Local;

/// <summary>The program a provider runs: its file, and the arguments that come before the caller's (a framework-dependent build is <c>dotnet &lt;dll&gt;</c>).</summary>
public sealed record ProgramFile(string FileName, IReadOnlyList<string> Prefix)
{
    /// <summary>The name its process runs under, by which a process id is told apart from another program's.</summary>
    public string ProcessName
    {
        get
        {
            // only Windows' .exe is dropped: Cogito2.Gateway.Host has no extension on Linux, whatever its dots suggest
            var name = System.IO.Path.GetFileName(this.FileName);
            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        }
    }
}

/// <summary>A program run to its end: its exit code and what it wrote, both streams together.</summary>
// TimedOut: it ran out of its time and was killed, and Output is what it wrote until then (ADR-0094).
public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut = false);

/// <summary>
/// The processes a provider starts and ends (ADR-0305), <c>local</c>'s launcher among them, behind an interface so that
/// its tests fake a machine. Nothing here takes a secret in an argument: the one secret, a connection key, goes on standard
/// input.
/// </summary>
public interface IProcesses
{
    /// <summary>Runs the program to its end with <paramref name="input"/> on its standard input, and answers how it ended.</summary>
    Task<ProcessResult> RunAsync(ProgramFile program, IReadOnlyList<string> arguments, string workingDirectory, string? input, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Starts the program detached from this process, so that it outlives it, and answers its process id.</summary>
    int StartDetached(ProgramFile program, IReadOnlyList<string> arguments, string workingDirectory);

    /// <summary>Whether a process of that id runs the program.</summary>
    bool IsRunning(int processId, ProgramFile program);

    /// <summary>Ends the process of that id, if it runs the program, and waits for it to go.</summary>
    Task KillAsync(int processId, ProgramFile program, CancellationToken cancellationToken);
}
