namespace Cogito.Supervisor.Providers.Setup;

/// <summary>What a run of the launcher answered: Setup's exit code, and what it and <c>sudo</c> wrote, both streams together.</summary>
// TimedOut: it ran out of its time, and Output is what it wrote until then (ADR-0094). Cut: the channel left some of the
// output out.
public sealed record LauncherResult(int ExitCode, string Output, bool TimedOut = false, bool Cut = false)
{
    /// <summary>The exit code reported when <c>sudo</c> itself cannot be run, as a shell reports a program it cannot find.</summary>
    public const int NotFound = 127;

    public bool Succeeded => this.ExitCode == 0;

    /// <summary>The lines it wrote, trimmed, none empty.</summary>
    public IReadOnlyList<string> Lines => this.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Whether <c>sudo</c> refused to run the launcher, rather than the launcher failing: it is not there, the user has
    /// no rule naming it, or the rule asks for a password, which <c>sudo -n</c> never prompts for.
    /// </summary>
    public bool RefusedBySudo =>
        this.ExitCode == NotFound
        || this.Lines.Any(line => line.StartsWith("sudo:", StringComparison.Ordinal) || line.StartsWith("sudo-rs:", StringComparison.Ordinal));
}

/// <summary>
/// The one way a provider reaches root on a harness's machine: for <c>local</c>, <c>sudo -n</c> running its own launcher,
/// <c>/usr/local/sbin/cogito-launcher</c> (ADR-0061); for <c>azure</c> and <c>aws</c>, the VM's run command running a
/// gateway's Setup at <c>/usr/local/sbin/cogito-gateway-setup</c> (ADR-0278); each with a target and its options. A
/// connection key goes on its standard input alone.
/// </summary>
public interface ILauncher
{
    /// <summary>The launcher's path, which the supervisor's sudoers rule names.</summary>
    string Path { get; }

    /// <summary>
    /// Whether standard input reaches Setup without being kept or shown anywhere (feature 0010 R24, ADR-0056): true for
    /// <c>local</c>'s pipe and <c>azure</c>'s protected parameter. A launcher that would keep it (SSM Run Command's
    /// parameters, kept in its history) answers false and refuses it, and <see cref="SetupActions"/> seals the connection
    /// key instead.
    /// </summary>
    bool CarriesSecretInput => true;

    // The machine it runs on, as a failure names it (feature 0087): a VM's or instance's name; a launcher that doesn't say
    // is "the machine".
    string Machine => "the machine";

    /// <summary>Runs the launcher with <paramref name="arguments"/>, <paramref name="standardInput"/> on its standard input.</summary>
    Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken);
}
