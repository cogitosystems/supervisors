namespace Cogito.Supervisor.Providers.Setup;

// What a fixed script run as root on a harness's machine did: its exit code, what it wrote (both streams), and whether
// it ran out of its time.
public sealed record ScriptResult(int ExitCode, string Output, bool TimedOut)
{
    // The last line it wrote, trimmed, or what to say for none.
    public string LastLine => this.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
}

// How a cloud provider runs one of its fixed scripts on a harness's machine, as root, through the cloud's own command
// channel (azure's managed Run Command, ADR-0030; aws's SSM Run Command, ADR-0048), with no network path to it. The
// environment's values are the script's variables: never a secret, since a cloud may keep them in its command history.
public interface IMachineScripts
{
    // The machine's name, for messages and logs.
    string Machine { get; }

    // Runs script with environment, waiting for it to end or its time to run out.
    // WorkFailedException: the cloud refused to run it.
    Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken);
}
