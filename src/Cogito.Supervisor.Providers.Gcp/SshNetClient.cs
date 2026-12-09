using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Cogito.Supervisor.Providers.Gcp;

// ISshClient over SSH.NET: one connection per session, offering only the Ed25519 host key algorithm, so that the key the
// VM presents is the kind its guest attributes publish, and trusting it only when it is that key, byte for byte. A
// mismatch closes the connection before authentication: nothing is sent.
internal sealed class SshNetClient : ISshClient
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    public async Task<SshResult> RunAsync(SshTarget target, string command, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(command);

        byte[] expected;
        try
        {
            expected = Convert.FromBase64String(target.HostKey);
        }
        catch (FormatException)
        {
            throw HostKeyRefused(target);
        }

        using var key = new ED25519Key(target.Key.PrivateKeyData);
        var info = new ConnectionInfo(target.Host, target.Port, target.User, new PrivateKeyAuthenticationMethod(target.User, new PrivateKeyFile(key)))
        {
            Timeout = ConnectTimeout,
        };
        foreach (var other in info.HostKeyAlgorithms.Keys.Where(name => name != LoginKey.Algorithm).ToList())
        {
            info.HostKeyAlgorithms.Remove(other);
        }

        using var client = new SshClient(info);
        var refused = false;
        client.HostKeyReceived += (_, received) =>
        {
            received.CanTrust = received.HostKeyName == LoginKey.Algorithm && CryptographicOperations.FixedTimeEquals(received.HostKey, expected);
            refused = !received.CanTrust;
        };

        try
        {
            await client.ConnectAsync(cancellationToken);
        }
        catch (Exception) when (refused)
        {
            throw HostKeyRefused(target);
        }
        catch (Exception ex) when (ex is SshException or SocketException or TimeoutException or IOException)
        {
            throw new WorkFailedException($"{target.Name} could not be reached over SSH at {target.Host}:{target.Port} as {target.User}: {ex.Message}");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var run = client.CreateCommand(command);
        var running = run.ExecuteAsync(limit.Token);
        await using (var input = run.CreateInputStream())
        {
            if (standardInput is not null)
            {
                await input.WriteAsync(Encoding.UTF8.GetBytes(standardInput), cancellationToken);
            }
        }

        try
        {
            await running;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SshResult(-1, run.Result + run.Error, TimedOut: true);
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException)
        {
            throw new WorkFailedException($"The SSH session to {target.Name} was cut off: {ex.Message}");
        }

        return new SshResult(run.ExitStatus ?? -1, run.Result + run.Error, TimedOut: false);
    }

    private static HostKeyRefusedException HostKeyRefused(SshTarget target) =>
        new($"{target.Name}'s host key is not the one Compute Engine publishes: nothing was sent.");
}
