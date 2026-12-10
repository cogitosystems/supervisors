using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws;

// The launcher on a machine's instance, run through SSM Run Command (R7, ADR-0048): each call is one AWS-RunShellScript
// command, exec /usr/local/sbin/cogito-gateway-setup <arguments>, as root. Run Command has no protected parameter: what is
// sent stays in the account's command history. So the launcher carries no secret input (ADR-0056): a call given standard
// input is refused before anything is sent, and SetupActions seals the connection key instead (R10, R24), so that only
// HPKE ciphertext for one install key is ever sent. Each argument is checked to be a word the shell reads as it is.
// Each call is logged at Debug, with its target, its command and exit code.
internal sealed partial class RunCommandLauncher(IAwsCloud cloud, MachineInstance instance, ILogger logger) : ILauncher
{
    public string Path => SetupActions.LauncherPath;

    public bool CarriesSecretInput => false;

    // The command a call sends: Setup with its arguments, its standard input empty.
    public static string Command(IReadOnlyList<string> arguments) =>
        $"exec {SetupActions.LauncherPath} {string.Join(' ', arguments)} < /dev/null";

    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var target = arguments.FirstOrDefault() ?? string.Empty;
        var name = AwsProvider.NameOf(instance);
        if (standardInput is not null)
        {
            throw new WorkFailedException(
                $"Setup's {target} on {name} was given standard input, which SSM Run Command would keep in the account's command history: nothing was sent (ADR-0056).");
        }

        if (arguments.FirstOrDefault(argument => !Argument().IsMatch(argument)) is { } refused)
        {
            throw new WorkFailedException($"Setup's {target} on {name} was given the argument '{refused}', which Run Command can't pass: nothing was sent.");
        }

        var watch = Stopwatch.StartNew();
        var result = await cloud.SendAsync(instance, Command(arguments), timeout, cancellationToken);
        if (result.TimedOut)
        {
            logger.LogWarning("The launcher's {Target} on {Instance} did not finish within {Timeout}.", target, name, timeout);
            throw new WorkFailedException($"Setup's {target} on {name} did not finish within {timeout}.");
        }

        logger.LogDebug(
            "The launcher's {Target} on {Instance} exited with code {ExitCode} after {Duration} ms.", target, name, result.ExitCode, watch.ElapsedMilliseconds);
        return new LauncherResult(result.ExitCode, result.Output);
    }

    // Setup's targets and options: letters, digits, '-', '.', '/', ':' and '_' (R7); a sealed value is base64url.
    [GeneratedRegex("^[A-Za-z0-9._/:-]+$")]
    private static partial Regex Argument();
}
