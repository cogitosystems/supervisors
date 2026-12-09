using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers.Gcp;

// The launcher on a harness's VM, over SSH (R7, ADR-0068): each call is one session running
// sudo -n /usr/local/sbin/cogito-gateway-setup <arguments>, as the supervisor's OS Login user, whose admin role gives it
// sudo with no password. Standard input reaches Setup through the session alone, kept nowhere, so the connection key goes
// on it (--key -), as on azure and local. Each argument is checked to be a word the shell reads as it is.
internal sealed partial class SshLauncher(GcpSsh ssh, HarnessVm vm) : ILauncher
{
    public string Path => SetupActions.LauncherPath;

    public bool CarriesSecretInput => true;

    // The command a call runs.
    public static string Command(IReadOnlyList<string> arguments) =>
        $"sudo -n {SetupActions.LauncherPath} {string.Join(' ', arguments)}";

    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var target = arguments.FirstOrDefault() ?? string.Empty;
        if (arguments.FirstOrDefault(argument => !Argument().IsMatch(argument)) is { } refused)
        {
            throw new WorkFailedException($"Setup's {target} on {vm.Name} was given the argument '{refused}', which the shell would read otherwise: nothing was sent.");
        }

        var result = await ssh.RunAsync(vm, $"Setup's {target}", Command(arguments), standardInput, timeout, cancellationToken);
        if (result.TimedOut)
        {
            throw new WorkFailedException($"Setup's {target} on {vm.Name} did not finish within {timeout}.");
        }

        return new LauncherResult(result.ExitCode, result.Output);
    }

    // Setup's targets and options: letters, digits, '-', '.', '/', ':' and '_' (R7); a sealed value is base64url.
    [GeneratedRegex("^[A-Za-z0-9._/:-]+$")]
    private static partial Regex Argument();
}
