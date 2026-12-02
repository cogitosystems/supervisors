using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Cogito.Supervisor.Host.Providers.Process;

/// <summary>
/// The machine's own processes. A gateway is started detached, as a unit would run it (ADR-0305): on Linux and macOS in
/// a session of its own through <c>setsid</c>, its standard streams on <c>/dev/null</c>; on Windows through the shell,
/// hidden, inheriting none of the supervisor's handles. So it outlives the supervisor, and holds none of its pipes open.
/// </summary>
public sealed class Processes : IProcesses
{
    public async Task<ProcessResult> RunAsync(
        ProgramFile program,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string? input,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program.FileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in program.Prefix.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException($"'{program.FileName}' did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);

        if (input is not null)
        {
            await process.StandardInput.WriteLineAsync(input.AsMemory(), cancellationToken);
        }

        process.StandardInput.Close();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is AggregateException or Win32Exception or InvalidOperationException)
            {
                // a child running as another user (Setup under sudo) cannot be signalled from here: the timeout is still
                // what is reported
            }

            throw;
        }

        return new ProcessResult(process.ExitCode, string.Concat(await output, await error).Trim());
    }

    public int StartDetached(ProgramFile program, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var all = program.Prefix.Concat(arguments).ToList();
        ProcessStartInfo start;

        if (OperatingSystem.IsWindows())
        {
            start = new ProcessStartInfo(program.FileName, string.Join(' ', all.Select(Quote)))
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
        }
        else
        {
            // `exec setsid` keeps the gateway's process id the one started here: setsid execs it in place, since this
            // child leads no process group. Its arguments go as the script's, never into the script itself.
            start = new ProcessStartInfo("/bin/sh")
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(File.Exists("/usr/bin/setsid") || File.Exists("/bin/setsid")
                ? "exec setsid \"$0\" \"$@\" </dev/null >/dev/null 2>&1"
                : "exec \"$0\" \"$@\" </dev/null >/dev/null 2>&1");
            start.ArgumentList.Add(program.FileName);
            foreach (var argument in all)
            {
                start.ArgumentList.Add(argument);
            }
        }

        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException($"'{program.FileName}' did not start.");
        return process.Id;
    }

    public bool IsRunning(int processId, ProgramFile program)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited && IsTheProgram(process, program);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public async Task KillAsync(int processId, ProgramFile program, CancellationToken cancellationToken)
    {
        System.Diagnostics.Process process;
        try
        {
            process = System.Diagnostics.Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (process)
        {
            if (process.HasExited || !IsTheProgram(process, program))
            {
                return;
            }

            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // it ended meanwhile
                return;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(limit.Token);
        }
    }

    /// <summary>
    /// Whether the process runs the program, so that a process id reused by another program after the gateway ended is
    /// never ended in its place. A framework-dependent build runs as <c>dotnet</c>.
    /// </summary>
    private static bool IsTheProgram(System.Diagnostics.Process process, ProgramFile program)
    {
        try
        {
            return string.Equals(process.ProcessName, program.ProcessName, StringComparison.OrdinalIgnoreCase)

                // Linux names a process by at most 15 characters of its file
                || (program.ProcessName.Length > 15 && program.ProcessName.StartsWith(process.ProcessName, StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(character => char.IsWhiteSpace(character) || character == '"'))
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            quoted.Append('\\', character == '"' ? (backslashes * 2) + 1 : backslashes);
            backslashes = 0;
            quoted.Append(character);
        }

        quoted.Append('\\', backslashes * 2).Append('"');
        return quoted.ToString();
    }
}
