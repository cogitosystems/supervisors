using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// <c>sudo -n /usr/local/sbin/cogito-launcher …</c> (ADR-0061): <c>local</c>'s own launcher, run as root through the one
/// sudoers rule the supervisor's install wrote, never prompting for a password, which runs a verified bundle's Setup or the
/// newest it has kept. Each run is logged with its target, the
/// harness it names, its exit code and duration, and what Setup wrote at Debug; Setup writes no key, and the key given
/// goes to its standard input.
/// </summary>
public sealed class Launcher(IProcesses processes, string workingDirectory, ILogger<Launcher> logger, string path = Launcher.DefaultPath) : ILauncher
{
    /// <summary>Where the supervisor's install places its launcher (ADR-0061): not a gateway's Setup, as azure's and aws's machines have.</summary>
    public const string DefaultPath = "/usr/local/sbin/cogito-launcher";

    public string Path => path;

    public string Machine => "this machine";

    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var target = arguments.FirstOrDefault() ?? string.Empty;
        var harness = HarnessIn(arguments);
        var watch = Stopwatch.StartNew();

        LauncherResult result;
        try
        {
            var ran = await processes.RunAsync(new ProgramFile("sudo", ["-n", path]), arguments, workingDirectory, standardInput, timeout, cancellationToken);
            result = new LauncherResult(ran.ExitCode, ran.Output, ran.TimedOut);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            // there is no sudo on this machine to run it with
            result = new LauncherResult(LauncherResult.NotFound, $"sudo: {exception.Message}");
        }

        if (result.TimedOut)
        {
            // what it wrote until then is answered, and SetupActions fails the work (ADR-0094)
            logger.LogWarning("The launcher's {Target} for harness {Harness} did not finish within {Timeout}.", target, harness, timeout);
            return result;
        }

        logger.LogInformation(
            "The launcher's {Target} for harness {Harness} exited with code {ExitCode} after {Duration} ms.", target, harness, result.ExitCode, watch.ElapsedMilliseconds);
        if (target == "logs")
        {
            // its entries may hold traces of conversations: never logged, not even encoded (feature 0088)
            return result;
        }

        foreach (var line in result.Lines)
        {
            logger.LogDebug("{Target} {Harness}: {Line}", target, harness, line);
        }

        return result;
    }

    // the harness a target names (--harness), or "none" for check, which acts on the machine
    private static string HarnessIn(IReadOnlyList<string> arguments)
    {
        var at = arguments.ToList().IndexOf(SetupActions.HarnessOption);
        return at >= 0 && at + 1 < arguments.Count ? arguments[at + 1] : "none";
    }
}
