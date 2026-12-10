using System.Text;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers.Gcp;

// A machine VM's fixed scripts, over SSH as root (R11, ADR-0068): sudo -n sh -s, the script on standard input after its
// environment, each value exported single-quoted.
internal sealed partial class GcpScripts(GcpSsh ssh, MachineVm vm) : IMachineScripts
{
    public const string Command = "sudo -n /bin/sh -s";

    public string Machine => vm.Name;

    // What a script with its environment is given as standard input.
    public static string Input(string script, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(environment);
        var input = new StringBuilder();
        foreach (var (name, value) in environment)
        {
            if (!Variable().IsMatch(name))
            {
                throw new ArgumentException($"'{name}' is not a variable's name.", nameof(environment));
            }

            input.Append("export ").Append(name).Append("='").Append(value.Replace("'", "'\\''", StringComparison.Ordinal)).Append("'\n");
        }

        return input.Append(script.ReplaceLineEndings("\n")).Append('\n').ToString();
    }

    public async Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var result = await ssh.RunAsync(vm, "a script", Command, Input(script, environment), timeout, cancellationToken);
        return new ScriptResult(result.ExitCode, result.Output, result.TimedOut);
    }

    [GeneratedRegex("^[A-Z_][A-Z0-9_]*$")]
    private static partial Regex Variable();
}
