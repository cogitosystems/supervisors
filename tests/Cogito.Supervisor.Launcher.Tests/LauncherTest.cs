namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>A launcher over a fake host, its root and its own file in a temporary folder deleted with the test.</summary>
public abstract class LauncherTest : IDisposable
{
    protected const string Harness = "5f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f";

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-launcher-" + Guid.NewGuid().ToString("N"));

    protected LauncherTest()
    {
        Directory.CreateDirectory(this.folder);
        this.Self = Path.Join(this.folder, "sbin", "cogito-launcher");
        Directory.CreateDirectory(Path.GetDirectoryName(this.Self)!);
        File.WriteAllText(this.Self, "the launcher");
        this.Paths = new LauncherPaths(Path.Join(this.folder, "lib", "cogito", "launcher"));
        this.Host = new FakeLauncherHost(this.Self);
    }

    private protected FakeLauncherHost Host { get; }

    private protected LauncherPaths Paths { get; }

    protected string Self { get; }

    protected StringWriter Output { get; } = new();

    protected IEnumerable<string> Lines => this.Output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    protected string LastLine => this.Lines.Last();

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A bundle of <paramref name="version"/> in the test's folder, as the supervisor downloads it.</summary>
    protected string Bundle(string version, string rid = "linux-x64", string? launcher = null) =>
        TestBundles.Write(Path.Join(this.folder, "bundles", $"{version}-{Guid.NewGuid():N}.tar.gz"), TestBundles.Files(version, rid, launcher));

    protected string BundlePath(string name) => Path.Join(this.folder, "bundles", name);

    protected Task<int> RunAsync(params string[] args) =>
        LauncherProgram.RunAsync(args, this.Host, this.Output, TestBundles.Verifier, this.Paths);

    /// <summary>The folders left under staging: none, after any run.</summary>
    protected string[] Staged => Directory.Exists(this.Paths.Staging) ? Directory.GetFileSystemEntries(this.Paths.Staging) : [];
}
