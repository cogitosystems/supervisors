using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>
/// The built variant run as a process (#5, R4): with the arguments a test gives it, its output captured, stopped with
/// <c>SIGTERM</c> as a service manager stops it, or killed. Nothing is asked of it on its standard input, which is
/// closed, as a service manager's is.
/// </summary>
public sealed partial class SupervisorRun : IAsyncDisposable
{
    private const int SigTerm = 15;

    private readonly Process process;
    private readonly ConcurrentQueue<string> output = new();

    private SupervisorRun(Process process)
    {
        this.process = process;
    }

    /// <summary>What it wrote, both streams together, line by line.</summary>
    public IReadOnlyList<string> Output => [.. this.output];

    public int Id => this.process.Id;

    public bool HasExited => this.process.HasExited;

    /// <summary>
    /// The executable the variant runs as: the dotnet the suite runs on, which runs the variant's build, and whose digest
    /// the variant reports as its build (ADR-0018).
    /// </summary>
    public static string Executable { get; } = Path.Join(
        Path.GetFullPath(Path.Join(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")),
        OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

    /// <summary>Starts the variant with <paramref name="arguments"/>, and <paramref name="environment"/> in its environment.</summary>
    public static SupervisorRun Start(IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(Executable)
        {
            // its settings, the catalogue its environment declares, are beside it
            WorkingDirectory = Path.GetDirectoryName(Repository.Variant)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        start.ArgumentList.Add(Repository.Variant);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException("The variant did not start.");
        var run = new SupervisorRun(process);
        process.OutputDataReceived += (_, line) => run.Said(line.Data);
        process.ErrorDataReceived += (_, line) => run.Said(line.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.StandardInput.Close();
        return run;
    }

    /// <summary>Its exit code, once it has exited within <paramref name="within"/>.</summary>
    public async Task<int> ExitedAsync(TimeSpan within)
    {
        using var limit = new CancellationTokenSource(within);
        try
        {
            await this.process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"The supervisor had not exited within {within}. It said:\n{this.Said()}");
        }

        return this.process.ExitCode;
    }

    /// <summary>Stops it with <c>SIGTERM</c>, as a service manager does, and answers its exit code.</summary>
    public Task<int> StopAsync()
    {
        if (Kill(this.process.Id, SigTerm) != 0)
        {
            throw new InvalidOperationException($"SIGTERM could not be sent to the supervisor ({Marshal.GetLastPInvokeError()}).");
        }

        return this.ExitedAsync(TimeSpan.FromMinutes(1));
    }

    /// <summary>Kills it, as a crash or a power cut would end it.</summary>
    public async Task KillAsync()
    {
        if (!this.process.HasExited)
        {
            this.process.Kill();
        }

        await this.process.WaitForExitAsync();
    }

    /// <summary>What it said, for a failure's message.</summary>
    public string Said() => string.Join('\n', this.output.Select(line => "  " + line));

    public async ValueTask DisposeAsync()
    {
        await this.KillAsync();
        this.process.Dispose();
    }

    private void Said(string? line)
    {
        if (line is not null)
        {
            this.output.Enqueue(line);
        }
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}

/// <summary>Processes a test leaves, which it kills: every one a <c>*.pid</c> file under its folder names, while it runs from under it.</summary>
internal static class Leftovers
{
    public static void Kill(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.pid", SearchOption.AllDirectories))
        {
            if (int.TryParse(File.ReadAllText(file).Trim(), CultureInfo.InvariantCulture, out var pid) && RunsFrom(pid, folder))
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.Kill();
                    process.WaitForExit(TimeSpan.FromSeconds(10));
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // ended meanwhile
                }
            }
        }
    }

    /// <summary>Whether process <paramref name="pid"/> runs, from a program under <paramref name="folder"/>.</summary>
    public static bool RunsFrom(int pid, string folder) =>
        ExecutableOf(pid) is { } executable && executable.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>The program process <paramref name="pid"/> runs, or none when it has ended (reaped or not).</summary>
    public static string? ExecutableOf(int pid)
    {
        try
        {
            return new FileInfo($"/proc/{pid}/exe").LinkTarget;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
