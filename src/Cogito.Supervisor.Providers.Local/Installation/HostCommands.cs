using System.ComponentModel;
using System.Diagnostics;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>The machine the process runs on.</summary>
internal sealed class HostCommands : IHostCommands
{
    public bool IsLinux => OperatingSystem.IsLinux();

    public bool IsRoot => System.Environment.IsPrivilegedProcess;

    public bool IsInputRedirected => Console.IsInputRedirected;

    public string ProcessPath => System.Environment.ProcessPath ?? throw new InvalidOperationException("The process has no path.");

    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, string? standardInput = null)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new CommandResult(CommandResult.NotFound, ex.Message);
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput);
        }

        process.StandardInput.Close();
        await process.WaitForExitAsync();

        return new CommandResult(process.ExitCode, string.Concat(await output, await error).Trim());
    }

    public string? ReadLine() => Console.ReadLine();

    // ENXIO, an IOException, when the process has no controlling terminal
    public ITerminal? OpenTerminal()
    {
        try
        {
            return new Terminal(new FileStream("/dev/tty", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, bufferSize: 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    public string ReadFile(string path) => File.ReadAllText(path);

    public void WriteFile(string path, string contents, UnixFileMode mode)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = mode;
        }

        using var stream = new FileStream(path, options);
        using (var writer = new StreamWriter(stream, leaveOpen: true))
        {
            writer.Write(contents);
        }

        // on the disk before it is renamed over another (ADR-0102)
        stream.Flush(flushToDisk: true);
    }

    public void DeleteFile(string path) => File.Delete(path);

    public void CopyFile(string from, string to, UnixFileMode mode)
    {
        File.Copy(from, to, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(to, mode);
        }
    }

    public void MoveFile(string from, string to) => File.Move(from, to, overwrite: true);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> DirectoriesIn(string path) => Directory.Exists(path) ? [.. Directory.EnumerateDirectories(path)] : [];

    public void CreateDirectory(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, mode);
        }
    }

    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);

    private sealed class Terminal(FileStream stream) : ITerminal
    {
        private readonly StreamReader reader = new(stream, leaveOpen: true);

        private readonly StreamWriter writer = new(stream, leaveOpen: true) { AutoFlush = true };

        public void Write(string text) => this.writer.Write(text);

        public string? ReadLine() => this.reader.ReadLine();

        public void Dispose()
        {
            this.reader.Dispose();
            this.writer.Dispose();
            stream.Dispose();
        }
    }
}
