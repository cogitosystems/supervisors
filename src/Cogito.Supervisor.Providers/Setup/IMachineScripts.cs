namespace Cogito.Supervisor.Providers.Setup;

// What a fixed script run on a harness's machine did: its exit code, what it wrote (both streams), and whether it ran out
// of its time; and whether the channel left some of its output out (ADR-0094).
public sealed record ScriptResult(int ExitCode, string Output, bool TimedOut, bool Cut = false)
{
    // The last line it wrote, trimmed, or what to say for none.
    public string LastLine => this.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
}

// How a provider runs one of its fixed scripts on a harness's machine (ADR-0063): through whatever channel the provider
// has, with the rights the provider's scripts need. azure runs them as root through managed Run Command (ADR-0030), and
// aws through SSM Run Command (ADR-0048); a fork's provider may run them over SSH as an unprivileged user, for example.
// What each script needs of its runner, it states (VmBundles). The environment's values are the script's variables:
// never a secret, since a channel may keep them in its history, as both clouds' command histories do.
public interface IMachineScripts
{
    // The machine's name, for messages and logs.
    string Machine { get; }

    // Runs script with environment, waiting for it to end or its time to run out.
    // WorkFailedException: the cloud refused to run it.
    Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken);
}
