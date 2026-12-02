using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Cogito.Supervisor.Image.Tests;

/// <summary>
/// The test variant's image, as the build program's test target built it for this machine (feature 0008 R3):
/// <c>supervisor-echo-test:&lt;version&gt;</c>, the version MinVer gave this build, and the executable it carries, which
/// the same target published (ADR-0022).
/// </summary>
public static class TestImage
{
    /// <summary>The image's tag.</summary>
    public static string Tag { get; } = $"supervisor-echo-test:{Version()}";

    /// <summary>This machine's runtime identifier, which the image's is.</summary>
    public static string Rid { get; } = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";

    /// <summary>The single-file executable the build program published for <see cref="Rid"/>, which the image carries.</summary>
    public static string Published { get; } = Path.Join(Root(), "artifacts", "publish", "echo-test", Rid, "cogito-supervisor");

    private static string Version() =>
        typeof(TestImage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Join(folder.FullName, "Supervisors.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Supervisors.slnx is in no folder above the image tests.");
    }
}

/// <summary>What became of a <c>docker</c> command.</summary>
public sealed record Ran(int ExitCode, string Output, string Error)
{
    public override string ToString() => $"exit code {this.ExitCode}\n{this.Output}{this.Error}";
}

/// <summary>
/// One supervisor container of the test variant's image, detached, on a volume of the test's, sharing the test's network
/// so that it reaches the stand-in on the loopback (<c>--network host</c>), with the settings a test gives it and those
/// the test variant needs: its provider's folder, and a heartbeat and refusal retry short enough to wait for.
/// </summary>
public sealed class SupervisorContainer
{
    /// <summary>How long a <c>docker</c> command may take: a restart waits for the supervisor to stop.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    private SupervisorContainer(string name)
    {
        this.Name = name;
    }

    public string Name { get; }

    /// <summary>The settings every container of the test variant's is started with.</summary>
    public static IReadOnlyDictionary<string, string> Needed { get; } = new Dictionary<string, string>
    {
        ["Echo__Folder"] = "/data/harnesses",
        ["Connection__HeartbeatInterval"] = "00:00:02",
        ["Connection__RefusedRetry"] = "00:00:03",
    };

    /// <summary>
    /// Starts a container named <paramref name="name"/> on <paramref name="volume"/>, with <paramref name="environment"/>
    /// beside what it needs, and <paramref name="arguments"/> after the image's entry point.
    /// </summary>
    public static async Task<SupervisorContainer> StartAsync(
        string name, string volume, IReadOnlyDictionary<string, string>? environment = null, IEnumerable<string>? arguments = null)
    {
        var started = await DockerAsync(["run", "--detach", .. Options(name, volume, environment), TestImage.Tag, .. arguments ?? []]);
        if (started.ExitCode != 0)
        {
            throw new InvalidOperationException($"The container {name} did not start: {started}");
        }

        return new SupervisorContainer(name);
    }

    /// <summary>Runs a container to its end, removing it, and answers what it said and its exit code.</summary>
    public static Task<Ran> RunAsync(string name, string volume, IReadOnlyDictionary<string, string> environment) =>
        DockerAsync(["run", "--rm", .. Options(name, volume, environment), TestImage.Tag]);

    /// <summary>Restarts it as a runtime would: stopped with <c>SIGTERM</c>, then started again with the same settings.</summary>
    public async Task RestartAsync() => await Checked(["restart", "--time", "30", this.Name]);

    /// <summary>Whether it runs, and how many times its runtime restarted it.</summary>
    public async Task<(bool Running, int Restarts)> StateAsync()
    {
        var state = (await Checked(["inspect", "--format", "{{.State.Running}} {{.RestartCount}}", this.Name])).Output.Trim().Split(' ');
        return (bool.Parse(state[0]), int.Parse(state[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The user id each of its processes runs as.</summary>
    public async Task<IReadOnlyList<string>> UsersAsync()
    {
        // docker top passes its options to ps, and needs the pid among the columns
        var top = await Checked(["top", this.Name, "-o", "pid,uid"]);
        return
        [
            .. top.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Skip(1)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]),
        ];
    }

    /// <summary>Copies <paramref name="path"/> out of it into <paramref name="to"/>.</summary>
    public Task CopyAsync(string path, string to) => Checked(["cp", $"{this.Name}:{path}", to]);

    /// <summary>What it wrote to its standard output and error, for a failure's message.</summary>
    public async Task<string> SaidAsync()
    {
        var logs = await DockerAsync(["logs", this.Name]);
        return logs.Output + logs.Error;
    }

    /// <summary>Removes it, running or not.</summary>
    public Task RemoveAsync() => Remove(this.Name);

    public static Task Remove(string name) => DockerAsync(["rm", "--force", "--volumes", name]);

    public static Task RemoveVolume(string volume) => DockerAsync(["volume", "rm", "--force", volume]);

    private static List<string> Options(string name, string volume, IReadOnlyDictionary<string, string>? environment)
    {
        List<string> options = ["--name", name, "--network", "host", "--volume", $"{volume}:/data"];
        foreach (var (key, value) in Needed.Concat(environment ?? new Dictionary<string, string>()))
        {
            options.AddRange(["--env", $"{key}={value}"]);
        }

        return options;
    }

    private static async Task<Ran> Checked(IEnumerable<string> arguments)
    {
        var ran = await DockerAsync(arguments);
        return ran.ExitCode == 0 ? ran : throw new InvalidOperationException($"docker {string.Join(' ', arguments)} failed: {ran}");
    }

    private static async Task<Ran> DockerAsync(IEnumerable<string> arguments)
    {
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

        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var limit = new CancellationTokenSource(Limit);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"docker {string.Join(' ', start.ArgumentList)} didn't finish within {Limit}.");
        }

        return new Ran(process.ExitCode, await output, await error);
    }
}
