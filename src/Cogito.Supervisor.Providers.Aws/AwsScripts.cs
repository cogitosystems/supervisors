using System.Text;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers.Aws;

// A machine's instance's fixed scripts, run through SSM Run Command (ADR-0048): the environment exported before the script,
// each value single-quoted. Run Command keeps the command in its history, which is why the environment is never a secret
// (IMachineScripts).
internal sealed partial class AwsScripts(IAwsCloud cloud, MachineInstance instance) : IMachineScripts
{
    public string Machine => AwsProvider.NameOf(instance);

    // The command a script with its environment is sent as.
    public static string Command(string script, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(environment);
        var command = new StringBuilder();
        foreach (var (name, value) in environment)
        {
            if (!Variable().IsMatch(name))
            {
                throw new ArgumentException($"'{name}' is not a variable's name.", nameof(environment));
            }

            command.Append("export ").Append(name).Append("='").Append(value.Replace("'", "'\\''", StringComparison.Ordinal)).Append("'\n");
        }

        return command.Append(script.ReplaceLineEndings("\n")).ToString();
    }

    public async Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var result = await cloud.SendAsync(instance, Command(script, environment), timeout, cancellationToken);
        return new ScriptResult(result.ExitCode, result.Output, result.TimedOut, result.Cut);
    }

    [GeneratedRegex("^[A-Z_][A-Z0-9_]*$")]
    private static partial Regex Variable();
}
