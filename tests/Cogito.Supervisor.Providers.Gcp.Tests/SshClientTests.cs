using System.Diagnostics;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>
/// SSH.NET behind ISshClient (R7, R10), against a real sshd in a container: it logs in with a key made in memory, runs a
/// command with its standard input, and refuses a host key other than the one given before anything is sent. Skipped
/// where docker can't run a Linux container.
/// </summary>
public sealed class SshClientTests
{
    // Scenario: An SSH call runs, its key pinned
    [Test]
    public async Task ACommandRunsWithItsStandardInputAndItsExitCode()
    {
        var key = LoginKey.Make();
        await using var sshd = await Sshd.StartAsync(key);

        var result = await new SshNetClient().RunAsync(sshd.Target(key), "cat; echo; id -un; exit 3", "the input", TimeSpan.FromMinutes(1), CancellationToken.None);

        await Assert.That(result.TimedOut).IsFalse();
        await Assert.That(result.ExitCode).IsEqualTo(3);
        await Assert.That(result.Output).IsEqualTo("the input\ncogito\n");
    }

    [Test]
    public async Task AHostKeyOtherThanTheOneGivenIsRefusedAndNothingIsRun()
    {
        var key = LoginKey.Make();
        await using var sshd = await Sshd.StartAsync(key);
        var other = Convert.ToBase64String(LoginKey.Blob(LoginKey.Make().Public));

        await Assert.ThrowsAsync<HostKeyRefusedException>(
            () => new SshNetClient().RunAsync(sshd.Target(key) with { HostKey = other }, "touch /tmp/ran", null, TimeSpan.FromMinutes(1), CancellationToken.None));

        await Assert.That((await sshd.ExecAsync("test", "-e", "/tmp/ran")).ExitCode).IsNotEqualTo(0);
        await Assert.That(await sshd.LogsAsync()).DoesNotContain("Accepted publickey");
    }

    [Test]
    public async Task AKeyNotRegisteredIsNotLoggedIn()
    {
        await using var sshd = await Sshd.StartAsync(LoginKey.Make());

        await Assert.ThrowsAsync<WorkFailedException>(
            () => new SshNetClient().RunAsync(sshd.Target(LoginKey.Make()), "true", null, TimeSpan.FromMinutes(1), CancellationToken.None));
    }

    [Test]
    public async Task ACommandOutOfItsTimeIsTimedOut()
    {
        var key = LoginKey.Make();
        await using var sshd = await Sshd.StartAsync(key);

        var result = await new SshNetClient().RunAsync(sshd.Target(key), "sleep 30", null, TimeSpan.FromSeconds(2), CancellationToken.None);

        await Assert.That(result.TimedOut).IsTrue();
    }

    // An sshd in an Alpine container, its user cogito logging in with the key given, its port published on the loopback.
    private sealed class Sshd : IAsyncDisposable
    {
        private const string Image = "alpine:3.22";

        private Sshd(string id, int port, string hostKey)
        {
            this.Id = id;
            this.Port = port;
            this.HostKey = hostKey;
        }

        public string Id { get; }

        public int Port { get; }

        public string HostKey { get; }

        public static async Task<Sshd> StartAsync(LoginKey key)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() || (await DockerAsync("info", "--format", "{{.OSType}}")) is not { ExitCode: 0 } info || info.Output.Trim() != "linux")
            {
                Skip.Test("docker can't run a Linux container here.");
            }

            var script =
                "apk add --no-cache openssh-server >/dev/null && ssh-keygen -A >/dev/null && adduser -D cogito && sed -i 's/^cogito:!/cogito:*/' /etc/shadow && " +
                $"mkdir -p /home/cogito/.ssh && echo '{key.OpenSsh}' > /home/cogito/.ssh/authorized_keys && chown -R cogito /home/cogito/.ssh && chmod 700 /home/cogito/.ssh && " +
                "chmod 600 /home/cogito/.ssh/authorized_keys && exec /usr/sbin/sshd -D -e";
            var run = await DockerAsync("run", "-d", "--rm", "-p", "127.0.0.1::22", Image, "sh", "-c", script);
            if (run.ExitCode != 0)
            {
                throw new InvalidOperationException($"docker run failed: {run.Error}");
            }

            var id = run.Output.Trim();
            var waited = Stopwatch.StartNew();
            while (!(await DockerAsync("logs", id)).Error.Contains("Server listening", StringComparison.Ordinal))
            {
                if (waited.Elapsed > TimeSpan.FromMinutes(2))
                {
                    await DockerAsync("rm", "-f", id);
                    throw new InvalidOperationException("sshd did not start within 2 minutes.");
                }

                await Task.Delay(250);
            }

            var port = (await DockerAsync("port", id, "22/tcp")).Output.Split('\n')[0].Trim().Split(':')[^1];
            var hostKey = (await DockerAsync("exec", id, "cat", "/etc/ssh/ssh_host_ed25519_key.pub")).Output;
            return new Sshd(id, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture), LoginKey.Base64Of(hostKey)!);
        }

        public SshTarget Target(LoginKey key) => new("harness-test", "127.0.0.1", this.Port, this.HostKey, "cogito", key);

        public Task<(int ExitCode, string Output, string Error)> ExecAsync(params string[] command) => DockerAsync(["exec", this.Id, .. command]);

        public async Task<string> LogsAsync()
        {
            var logs = await DockerAsync("logs", this.Id);
            return logs.Output + logs.Error;
        }

        public async ValueTask DisposeAsync() => await DockerAsync("rm", "-f", this.Id);

        private static async Task<(int ExitCode, string Output, string Error)> DockerAsync(params string[] arguments)
        {
            var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            try
            {
                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                return (process.ExitCode, await output, await error);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return (-1, string.Empty, ex.Message);
            }
        }
    }
}
