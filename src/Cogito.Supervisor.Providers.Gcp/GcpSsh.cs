using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

// The one channel onto a harness's VM (R7, ADR-0068): an SSH session to its internal address, port 22, as the supervisor's
// OS Login user, the VM's host key checked against the one its guest attributes publish. A VM that publishes none, or
// presents another, is sent nothing. Each session is logged at Debug with its VM, what it ran, its exit code and how long
// it took; never its standard input.
internal sealed class GcpSsh(IGcpCloud cloud, ISshClient ssh, OsLoginKeys keys, ILogger logger)
{
    public const int Port = 22;

    // Runs command on vm. what: what it is, for the log (Setup's target, a script, the bootstrap's wait).
    // WorkFailedException: the VM has no internal address or host key, presents another key, or can't be reached.
    public async Task<SshResult> RunAsync(HarnessVm vm, string what, string command, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var address = vm.InternalAddress ?? throw new WorkFailedException($"{vm.Name} has no internal address: nothing was sent.");
        var hostKey = LoginKey.Base64Of(await cloud.HostKeyAsync(vm, cancellationToken))
            ?? throw new WorkFailedException($"{vm.Name}'s host key is not the one Compute Engine publishes: it publishes none yet, so nothing was sent.");
        var (key, user) = await keys.CurrentAsync(cancellationToken);

        var watch = Stopwatch.StartNew();
        SshResult result;
        try
        {
            result = await ssh.RunAsync(new SshTarget(vm.Name, address, Port, hostKey, user, key), command, standardInput, timeout, cancellationToken);
        }
        catch (HostKeyRefusedException refused)
        {
            logger.LogWarning("{Vm} ({Address}) presented a host key other than the one Compute Engine publishes: nothing was sent.", vm.Name, address);
            throw new WorkFailedException(refused.Message, refused);
        }

        logger.LogDebug(
            "SSH {What} on {Vm} ({Address}) exited with code {ExitCode} after {Duration} ms{TimedOut}.",
            what,
            vm.Name,
            address,
            result.ExitCode,
            watch.ElapsedMilliseconds,
            result.TimedOut ? ", out of its time" : string.Empty);
        return result;
    }
}
