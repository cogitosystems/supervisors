using Cogito.Supervisor.Providers.Local.Installation;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>A command the installer ran, with what it wrote to the command's standard input.</summary>
internal sealed record Command(string File, IReadOnlyList<string> Arguments, string? StandardInput)
{
    public string Line => $"{this.File} {string.Join(' ', this.Arguments)}";
}

/// <summary>
/// A Linux machine with systemd, as far as the installer can tell: it keeps the files written outside the data folder
/// (<c>/etc/…</c>), its users, and every command run with its standard input. The data folder is a real one, because
/// the secret store is.
/// </summary>
internal sealed class FakeHost : IHostCommands
{
    // a machine whose kernel offers the sandbox's controllers (ADR-0101), as most do
    public FakeHost() => this.Files[SandboxControllers.ControllersPath] = "cpuset cpu io memory pids";

    // the person's terminal, /dev/tty (ADR-0102); none by default, as under automation
    public FakeTerminal? Terminal { get; set; }

    public int TerminalsOpened { get; private set; }

    // files the machine refuses to write, as a read-only /boot/firmware does
    public HashSet<string> Unwritable { get; } = [];

    public bool IsLinux { get; set; } = true;

    public bool IsRoot { get; set; } = true;

    public bool IsInputRedirected { get; set; } = true;

    public string ProcessPath { get; set; } = "/opt/cogito/supervisor/cogito-supervisor";

    /// <summary>What <c>systemctl --version</c> prints first; <see langword="null"/> for a machine without systemctl.</summary>
    public string? Systemd { get; set; } = "systemd 257 (257.9-1~deb13u1)";

    public bool HasSystemdCreds { get; set; } = true;

    public bool HasTpm { get; set; } = true;

    /// <summary>Whether <c>sudo</c> and <c>visudo</c> are on the path.</summary>
    public bool HasSudo { get; set; } = true;

    /// <summary>What <c>visudo -cf</c> answers of a sudoers file: 0 when it parses.</summary>
    public int VisudoExitCode { get; set; }

    /// <summary>The start of a command line that fails, with exit code 1.</summary>
    public string? Failing { get; set; }

    /// <summary>What the installed supervisor's <c>check</c> answers when run under <c>systemd-run</c>.</summary>
    public CommandResult Check { get; set; } = new(0, "  passed  platform: The platform at https://api.cogito2.test/ answers.");

    public Dictionary<string, string> Files { get; } = [];

    public Dictionary<string, UnixFileMode> Modes { get; } = [];

    public HashSet<string> Directories { get; } = [];

    public HashSet<string> Users { get; } = [];

    public List<Command> Commands { get; } = [];

    public Queue<string> Input { get; } = new();

    public List<string> DeletedDirectories { get; } = [];

    /// <summary>The command lines run, in order.</summary>
    public IEnumerable<string> Lines => this.Commands.Select(command => command.Line);

    /// <summary>What was piped to <c>systemd-creds encrypt</c>: the store key, or a weak host's identity, as the installer hands it over.</summary>
    public string? SealedInput => this.Commands.SingleOrDefault(command => command.Line.StartsWith("systemd-creds encrypt", StringComparison.Ordinal))?.StandardInput;

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, string? standardInput = null)
    {
        var command = new Command(file, [.. arguments], standardInput);
        this.Commands.Add(command);
        return Task.FromResult(this.Answer(command));
    }

    public string? ReadLine() => this.Input.TryDequeue(out var line) ? line : null;

    public ITerminal? OpenTerminal()
    {
        this.TerminalsOpened++;
        return this.Terminal;
    }

    public bool FileExists(string path) => this.Files.ContainsKey(path);

    public string ReadFile(string path) => this.Files[path];

    public void WriteFile(string path, string contents, UnixFileMode mode)
    {
        this.RefuseUnwritable(path);
        this.Files[path] = contents;
        this.Modes[path] = mode;
    }

    public void DeleteFile(string path) => this.Files.Remove(path);

    public void CopyFile(string from, string to, UnixFileMode mode)
    {
        this.RefuseUnwritable(to);
        this.Files[to] = this.Files[from];
        this.Modes[to] = mode;
    }

    public void MoveFile(string from, string to)
    {
        this.Files[to] = this.Files[from];
        this.Modes[to] = this.Modes.GetValueOrDefault(from);
        this.Files.Remove(from);
        this.Modes.Remove(from);
    }

    // the real disk only for the tests' own folders under temp: the machine running the tests (/etc/sudoers.d on a Linux
    // runner) is never the fake machine's
    public bool DirectoryExists(string path) =>
        this.Directories.Contains(path)
        || (Path.GetFullPath(path).StartsWith(Path.GetTempPath(), StringComparison.Ordinal) && Directory.Exists(path));

    // the folders directly in path that hold a file the test wrote, or that were created
    public IReadOnlyList<string> DirectoriesIn(string path)
    {
        var prefix = path.TrimEnd('/') + "/";
        return [.. this.Files.Keys.Concat(this.Directories)
            .Where(item => item.StartsWith(prefix, StringComparison.Ordinal) && item.Length > prefix.Length)
            .Select(item => item[prefix.Length..])
            .Where(rest => rest.Contains('/', StringComparison.Ordinal) || this.Directories.Contains(prefix + rest))
            .Select(rest => prefix + rest.Split('/')[0])
            .Distinct(StringComparer.Ordinal)];
    }

    public void CreateDirectory(string path, UnixFileMode mode)
    {
        this.Directories.Add(path);
        this.Modes[path] = mode;
    }

    public void DeleteDirectory(string path)
    {
        this.DeletedDirectories.Add(path);
        this.Directories.Remove(path);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private void RefuseUnwritable(string path)
    {
        if (this.Unwritable.Contains(path))
        {
            throw new IOException($"Read-only file system : '{path}'");
        }
    }

    private CommandResult Answer(Command command)
    {
        if (this.Failing is not null && command.Line.StartsWith(this.Failing, StringComparison.Ordinal))
        {
            return new CommandResult(1, "it did not work");
        }

        switch (command.File, command.Arguments.FirstOrDefault())
        {
            case ("systemd-creds", "--version"):
                return this.HasSystemdCreds ? new CommandResult(0, "systemd 257") : new CommandResult(CommandResult.NotFound, "No such file or directory");
            case ("systemd-creds", "has-tpm2"):
                return new CommandResult(this.HasTpm ? 0 : 1, this.HasTpm ? "yes" : "no");
            case ("systemd-creds", "encrypt"):
                // The sealed credential: whatever it holds, it is not what came in.
                this.Files[command.Arguments[^1]] = "sealed";
                return new CommandResult(0, string.Empty);
            case ("systemctl", "--version"):
                return this.Systemd is null
                    ? new CommandResult(CommandResult.NotFound, "No such file or directory")
                    : new CommandResult(0, this.Systemd + "\n+PAM +AUDIT +SELINUX +APPARMOR");
            case ("id", _):
                return new CommandResult(this.Users.Contains(command.Arguments[^1]) ? 0 : 1, string.Empty);
            case ("systemd-run", _):
                return this.Check;
            case ("sudo" or "visudo", "--version"):
                return this.HasSudo ? new CommandResult(0, "Sudo version 1.9.16p2") : new CommandResult(CommandResult.NotFound, "No such file or directory");
            case ("visudo", "-cf"):
                return this.VisudoExitCode == 0
                    ? new CommandResult(0, $"{command.Arguments[^1]}: parsed OK")
                    : new CommandResult(this.VisudoExitCode, $"{command.Arguments[^1]}: syntax error");
            case ("useradd", _):
                this.Users.Add(command.Arguments[^1]);
                return new CommandResult(0, string.Empty);
            default:
                return new CommandResult(0, string.Empty);
        }
    }
}

// a terminal that answers what the test scripts, and keeps what was written to it
internal sealed class FakeTerminal : ITerminal
{
    private readonly System.Text.StringBuilder written = new();

    private readonly Queue<string> answers;

    public FakeTerminal(params string[] answers) => this.answers = new(answers);

    public string Written => this.written.ToString();

    public bool Disposed { get; private set; }

    public void Write(string text) => this.written.Append(text);

    public string? ReadLine() => this.answers.TryDequeue(out var answer) ? answer : null;

    public void Dispose() => this.Disposed = true;
}
