using Cogito.Supervisor.Host.Tests.Fakes;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// <c>Log</c> (feature 0009 R15, ADR-0037): <c>file</c>, the default, writes <c>&lt;data&gt;/logs</c>; <c>console</c>
/// writes the same lines to standard output and makes no <c>logs</c> folder; anything else exits 2. Each run stops at its
/// key source, which it logs: none is named.
/// </summary>
public sealed class LogTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-log-" + Guid.NewGuid().ToString("N"));

    public LogTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private string Data => Path.Combine(this.folder, "data");

    private string Logs => Path.Combine(this.Data, "logs");

    [Test]
    [Arguments("--log")]
    [Arguments("--Log")]
    public async Task WithConsoleTheLogIsOnStandardOutputAndNoLogsFolderIsMade(string setting)
    {
        var (exitCode, output, standardOutput) = this.Run(setting, "console");

        await Assert.That(exitCode).IsEqualTo(2).Because(output);
        await Assert.That(standardOutput).Contains("[ERR] No key source is named.");
        await Assert.That(standardOutput).Contains("Stopping with exit code 2.");
        await Assert.That(Directory.Exists(this.Data)).IsTrue();
        await Assert.That(Directory.Exists(this.Logs)).IsFalse();
    }

    [Test]
    public async Task ByDefaultTheLogIsAFileAndNotOnStandardOutput()
    {
        var (exitCode, _, standardOutput) = this.Run();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(standardOutput).DoesNotContain("Stopping with exit code 2.");
        await Assert.That(string.Concat(Directory.GetFiles(this.Logs).Select(File.ReadAllText))).Contains("[ERR] No key source is named.");
    }

    [Test]
    public async Task AnUnknownLogExitsWithTwoSayingItIsFileOrConsole()
    {
        var (exitCode, output, _) = this.Run("--log", "syslog");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("Log is file or console, not 'syslog'.");
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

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
    }

    /// <summary>
    /// Runs the supervisor as Production, answering what it said and what reached standard output meanwhile, which
    /// TUnit captures for this test alone.
    /// </summary>
    private (int ExitCode, string Output, string StandardOutput) Run(params string[] args)
    {
        var output = new StringWriter();
        var before = TestContext.Current!.GetStandardOutput().Length;
        var exitCode = FakeRegistration.Run(["--environment", "Production", "--data", this.Data, .. args], output);
        return (exitCode, output.ToString(), TestContext.Current!.GetStandardOutput()[before..]);
    }
}
