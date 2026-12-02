using System.ComponentModel;
using System.Diagnostics;
using Cogito.Supervisor.Host.Providers.Process;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Providers.Local;

/// <summary>
/// <c>sudo -n /usr/local/sbin/cogito-gateway-setup …</c> (ADR-0278, ADR-0340): the launcher, run as root through the one
/// sudoers rule the supervisor's install wrote, never prompting for a password. Each run is logged with its target, exit
/// code and duration, and what Setup wrote at Debug; Setup writes no key, and the key given goes to its standard input.
/// </summary>
public sealed class Launcher(IProcesses processes, string workingDirectory, ILogger<Launcher> logger, string path = Launcher.DefaultPath) : ILauncher
{
    /// <summary>Where the supervisor's install and Setup itself place the launcher (ADR-0278).</summary>
    public const string DefaultPath = SetupActions.LauncherPath;

    public string Path => path;

    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var target = arguments.FirstOrDefault() ?? string.Empty;
        var watch = Stopwatch.StartNew();

        LauncherResult result;
        try
        {
            var ran = await processes.RunAsync(new ProgramFile("sudo", ["-n", path]), arguments, workingDirectory, standardInput, timeout, cancellationToken);
            result = new LauncherResult(ran.ExitCode, ran.Output);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            // there is no sudo on this machine to run it with
            result = new LauncherResult(LauncherResult.NotFound, $"sudo: {exception.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The launcher's {Target} did not finish within {Timeout}.", target, timeout);
            throw new WorkFailedException($"Setup's {target} did not finish within {timeout}.");
        }

        logger.LogInformation("The launcher's {Target} exited with code {ExitCode} after {Duration} ms.", target, result.ExitCode, watch.ElapsedMilliseconds);
        foreach (var line in result.Lines)
        {
            logger.LogDebug("{Target}: {Line}", target, line);
        }

        return result;
    }
}
