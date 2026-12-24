using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

// The launcher on a harness's VM, run through managed Run Command (R8, ADR-0030): a fixed script that runs only the
// launcher, as root, with Setup's target and options in the parameter SETUP_ARGS and the connection key, when there is
// one, in the protected parameter SETUP_INPUT, piped to its standard input. The run command is deleted after each call
// (IAzureCloud.RunAsync), so no protected parameter outlives its run. Each call is logged at Debug, with its target and
// exit code and never its input.
// runCommand: the run command it runs on, cogito-setup for work and cogito-logs for a read of logs (feature 0088, ADR-0096).
internal sealed partial class RunCommandLauncher(IAzureCloud cloud, string vm, ILogger logger, string runCommand = ArmAzureCloud.RunCommandName) : ILauncher
{
    public const string ArgumentsParameter = "SETUP_ARGS";

    public const string InputParameter = "SETUP_INPUT";

    // The only script a call runs. SETUP_ARGS is split into words unquoted, so each argument is checked to hold no space,
    // quote or pattern character first (Argument).
    public static readonly string Script =
        """
        set -eu
        if [ -n "${SETUP_INPUT:-}" ]; then printf '%s' "$SETUP_INPUT" | exec /usr/local/sbin/cogito-gateway-setup $SETUP_ARGS
        else exec /usr/local/sbin/cogito-gateway-setup $SETUP_ARGS < /dev/null; fi
        """.ReplaceLineEndings("\n");

    public string Path => SetupActions.LauncherPath;

    public string Machine => vm;

    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var target = arguments.FirstOrDefault() ?? string.Empty;
        if (arguments.FirstOrDefault(argument => !Argument().IsMatch(argument)) is { } refused)
        {
            throw new WorkFailedException($"Setup's {target} on {vm} was given the argument '{refused}', which the run command can't pass: nothing was run.");
        }

        var watch = Stopwatch.StartNew();
        var result = await cloud.RunAsync(
            vm,
            runCommand,
            Script,
            new Dictionary<string, string> { [ArgumentsParameter] = string.Join(' ', arguments) },
            standardInput is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [InputParameter] = standardInput },
            timeout,
            cancellationToken);

        if (!result.TimedOut)
        {
            logger.LogDebug("The launcher's {Target} on {Vm} exited with code {ExitCode} after {Duration} ms.", target, vm, result.ExitCode, watch.ElapsedMilliseconds);
        }

        // one that ran out of its time answers what it wrote until then, and SetupActions fails the work (ADR-0094)
        return new LauncherResult(result.ExitCode, result.Output, result.TimedOut, result.Cut);
    }

    // Setup's targets and options: words with no space, quote or pattern character.
    [GeneratedRegex("^[A-Za-z0-9._/:=@+-]+$")]
    private static partial Regex Argument();
}
