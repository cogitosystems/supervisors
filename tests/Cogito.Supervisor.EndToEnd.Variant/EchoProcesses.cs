using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Cogito.Supervisor.EndToEnd.Variant;

/// <summary>
/// A harness's processes, its gateway and its runtime, as the provider starts them: detached, with nothing of the
/// supervisor's held open (no standard stream), so that they outlive it; each process id kept in a file in the
/// harness's folder, by which a later supervisor finds them again. A process id names one of them only while the
/// process it names runs from under the harness's folder.
/// </summary>
internal static partial class EchoProcesses
{
    public const string GatewayFile = "gateway.pid";

    public const string RuntimeFile = "runtime.pid";

    private const int SigTerm = 15;

    /// <summary>How long a process stopped with <c>SIGTERM</c> has to end before it is killed: a gateway says goodbye first.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Starts <paramref name="program"/> with <paramref name="arguments"/>, detached, and keeps its process id in
    /// <paramref name="pidFile"/>.
    /// </summary>
    public static int Start(string program, IReadOnlyList<string> arguments, string pidFile)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Path.GetDirectoryName(program)!,
            UseShellExecute = false,
            CreateNoWindow = true,

            // redirected, then closed at once: the process holds nothing of the supervisor's, and its console writes
            // go nowhere once the supervisor has gone (it logs to its data folder)
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"'{program}' did not start.");
        process.StandardInput.Close();
        process.StandardOutput.Close();
        process.StandardError.Close();

        File.WriteAllText(pidFile, process.Id.ToString(CultureInfo.InvariantCulture));
        return process.Id;
    }

    /// <summary>The process <paramref name="pidFile"/> names, while it runs a program under <paramref name="folder"/>; otherwise none.</summary>
    public static int? Running(string pidFile, string folder)
    {
        if (!File.Exists(pidFile) || !int.TryParse(File.ReadAllText(pidFile).Trim(), CultureInfo.InvariantCulture, out var pid))
        {
            return null;
        }

        return ExecutableOf(pid) is { } executable && executable.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? pid
            : null;
    }

    /// <summary>The program a running process was started from, or none when no process runs with that id.</summary>
    public static string? ExecutableOf(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            // a process that has ended, though not yet reaped, has no executable to read
            try
            {
                return new FileInfo($"/proc/{pid}/exe").LinkTarget;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited ? null : process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Stops the process <paramref name="pidFile"/> names, if it runs from under <paramref name="folder"/>: with
    /// <c>SIGTERM</c>, so that a gateway says goodbye, and killed if it has not ended in time. The file is then deleted.
    /// </summary>
    public static async Task StopAsync(string pidFile, string folder, CancellationToken cancellationToken)
    {
        if (Running(pidFile, folder) is { } pid)
        {
            if (!OperatingSystem.IsWindows() && Kill(pid, SigTerm) == 0)
            {
                var deadline = DateTimeOffset.UtcNow + Grace;
                while (ExecutableOf(pid) is not null && DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(100, cancellationToken);
                }
            }

            if (ExecutableOf(pid) is not null)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.Kill();
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // it ended meanwhile
                }

                // read as Running reads it, so that one ended but not yet reaped counts as ended
                var deadline = DateTimeOffset.UtcNow + Grace;
                while (ExecutableOf(pid) is not null && DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(100, cancellationToken);
                }
            }
        }

        File.Delete(pidFile);
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
