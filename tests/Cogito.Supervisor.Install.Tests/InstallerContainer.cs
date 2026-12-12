using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Cogito.Supervisor.Install.Tests;

/// <summary>What became of one run of the installer.</summary>
/// <param name="ExitCode">The installer's exit code.</param>
/// <param name="Output">What it wrote to its standard output.</param>
/// <param name="Error">What it wrote to its standard error.</param>
/// <param name="Files">Every file under <c>/opt/cogito-supervisor</c> after it ran, sorted.</param>
/// <param name="InstalledWith">The arguments the installed <c>supervisor.sh</c> was run with, if it was.</param>
public sealed record Installed(int ExitCode, string Output, string Error, IReadOnlyList<string> Files, IReadOnlyList<string>? InstalledWith)
{
    public override string ToString() =>
        $"exit code {this.ExitCode}\n--- output\n{this.Output}\n--- error\n{this.Error}\n--- files\n{string.Join('\n', this.Files)}";
}

/// <summary>
/// The installer run as the one line runs it, <c>curl -fsSL &lt;host&gt;/supervisor/install.sh | sh -s -- …</c>, in a
/// fresh <c>ubuntu:24.04</c> container with <c>curl</c> and <c>openssl</c> added, that says it runs systemd, and that
/// shares the test's network so that it reaches the stand-in host on the loopback. It runs as root unless told
/// otherwise, so that it installs to a real <c>/opt</c>.
/// </summary>
public static class InstallerContainer
{
    private const string Image = "cogito-supervisor-install-tests";

    // #63: a mirror that stalls times out within 30 seconds, so that apt's retries try again, rather than waiting until the
    // build's limit
    private const string Dockerfile = """
        FROM ubuntu:24.04
        RUN apt-get -o Acquire::Retries=5 -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 update \
         && apt-get -o Acquire::Retries=5 -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 install -y --no-install-recommends curl openssl ca-certificates \
         && rm -rf /var/lib/apt/lists/* \
         && mkdir -p /run/systemd/system
        """;

    // runs `before`, then the one line, then says what it left: each part after a line of its own
    private const string Script = """
        address=$1
        shift
        sh -c "$BEFORE"
        curl -fsSL "$address/supervisor/install.sh" | sh -s -- "$@" >/tmp/output 2>/tmp/error
        echo "$?"
        echo '@@ output'
        cat /tmp/output
        echo '@@ error'
        cat /tmp/error
        echo '@@ files'
        if [ -d /opt/cogito-supervisor ]; then find /opt/cogito-supervisor -type f | sort; fi
        echo '@@ installed-with'
        cat /opt/cogito-supervisor/*/installed-with 2>/dev/null || echo '@@ none'
        """;

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    // #63: each attempt at building the image, which downloads
    private static readonly TimeSpan BuildLimit = TimeSpan.FromMinutes(5);

    private static readonly Lazy<Task> Built = new(BuildAsync);

    /// <summary>This machine's runtime identifier, which the container's is.</summary>
    public static string ThisMachine { get; } = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";

    // the container runs natively, whatever image of ubuntu:24.04 the machine has pulled
    private static string Platform => ThisMachine == "linux-arm64" ? "linux/arm64" : "linux/amd64";

    /// <summary>The runtime identifier this machine isn't.</summary>
    public static string OtherMachine { get; } = ThisMachine == "linux-x64" ? "linux-arm64" : "linux-x64";

    /// <summary>
    /// Runs the installer <paramref name="host"/> serves with <paramref name="arguments"/>, after <paramref name="before"/>
    /// (a shell command), all as <paramref name="user"/> (a uid) or root.
    /// </summary>
    public static async Task<Installed> RunAsync(StandInHost host, IEnumerable<string> arguments, string before = ":", string? user = null)
    {
        await Built.Value;

        List<string> run = ["run", "--rm", "--platform", Platform, "--network", "host", "--env", $"BEFORE={before}"];
        if (user is not null)
        {
            run.AddRange(["--user", user]);
        }

        run.AddRange([Image, "sh", "-c", Script.ReplaceLineEndings("\n"), "sh", host.Address]);
        run.AddRange(arguments);
        var (exitCode, output, error) = await DockerAsync(run);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"The installer's container failed with exit code {exitCode}:\n{output}{error}");
        }

        return Parse(output);
    }

    private static Installed Parse(string output)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal) { ["exit"] = [] };
        var current = sections["exit"];
        foreach (var line in lines)
        {
            if (line.StartsWith("@@ ", StringComparison.Ordinal) && line != "@@ none")
            {
                current = sections[line[3..]] = [];
                continue;
            }

            current.Add(line);
        }

        string Text(string name) => string.Join('\n', sections[name]).Trim();
        var installedWith = sections["installed-with"].Where(line => line.Length > 0).ToList();
        return new Installed(
            int.Parse(Text("exit"), System.Globalization.CultureInfo.InvariantCulture),
            Text("output"),
            Text("error"),
            [.. sections["files"].Where(line => line.Length > 0)],
            installedWith is ["@@ none"] ? null : installedWith);
    }

    // built once a run, from ubuntu:24.04 for this machine (--pull, or a builder may take another platform's image the
    // machine holds), and tried three times, since it downloads: an attempt that outlives BuildLimit is one that failed (#63)
    private static async Task BuildAsync()
    {
        var failures = new StringBuilder();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var (exitCode, output, error) = await DockerAsync(["build", "--pull", "--platform", Platform, "--tag", Image, "-"], Dockerfile.ReplaceLineEndings("\n"), BuildLimit);
                if (exitCode == 0)
                {
                    return;
                }

                failures.Append(CultureInfo.InvariantCulture, $"Attempt {attempt}, exit code {exitCode}:\n{output}{error}\n");
            }
            catch (TimeoutException timedOut)
            {
                failures.Append(CultureInfo.InvariantCulture, $"Attempt {attempt}: {timedOut.Message}\n");
            }

            await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
        }

        throw new InvalidOperationException($"The installer's image didn't build:\n{failures}");
    }

    private static async Task<(int ExitCode, string Output, string Error)> DockerAsync(IEnumerable<string> arguments, string? input = null, TimeSpan? limitedTo = null)
    {
        var within = limitedTo ?? Limit;
        var start = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("The installer's tests run it in Docker, and there's no docker here.", ex);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input);
            }

            process.StandardInput.Close();

            using var limit = new CancellationTokenSource(within);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                // what it printed before it was cut off says which step stalled (#63)
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw new TimeoutException(
                    $"docker {string.Join(' ', start.ArgumentList)} didn't finish within {within.TotalMinutes} minutes:\n{await output}{await error}");
            }

            return (process.ExitCode, await output, await error);
        }
    }
}
