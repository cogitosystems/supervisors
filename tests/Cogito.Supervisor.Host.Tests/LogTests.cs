using Cogito.Supervisor.Host.Tests.Fakes;

namespace Cogito.Supervisor.Host.Tests;

// Log (feature 0009 R15, ADR-0037): file, the default, writes a file a day in <data>/logs; console writes the same lines to
// standard output and no file a day; anything else exits 2. Whichever it is, every line also goes to
// <data>/logs/recent/supervisor.json as JSON (feature 0089 R1, ADR-0099). Each run stops at its key source, which it logs:
// none is named.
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
    public async Task WithConsoleTheLogIsOnStandardOutputAndNoFileADayIsWritten(string setting)
    {
        var (exitCode, output, standardOutput) = this.Run(setting, "console");

        await Assert.That(exitCode).IsEqualTo(2).Because(output);
        await Assert.That(standardOutput).Contains("[ERR] No key source is named.");
        await Assert.That(standardOutput).Contains("Stopping with exit code 2.");
        await Assert.That(Directory.Exists(this.Data)).IsTrue();
        await Assert.That(Directory.GetFiles(this.Logs)).IsEmpty();
        await Assert.That(this.Recent()).Contains("No key source is named.");
    }

    [Test]
    public async Task ByDefaultTheLogIsAFileAndNotOnStandardOutput()
    {
        var (exitCode, _, standardOutput) = this.Run();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(standardOutput).DoesNotContain("Stopping with exit code 2.");
        await Assert.That(string.Concat(Directory.GetFiles(this.Logs).Select(File.ReadAllText))).Contains("[ERR] No key source is named.");
        await Assert.That(this.Recent()).Contains("No key source is named.");
    }

    // Feature 0089 R1, R2: the recent log's last line is the message, its level and its source, read back as an entry
    [Test]
    [Arguments("file")]
    [Arguments("console")]
    public async Task EitherWayTheRecentLogHoldsTheLineWithItsLevelAndSource(string log)
    {
        this.Run("--log", log);

        var entry = new Cogito.Supervisor.Host.Logs.RecentLog(this.Logs).Latest(Cogito.Supervisor.Host.Logs.RecentLog.ReadBytes)[^1];
        // as Serilog renders a message, a string value quoted
        await Assert.That(entry.Text).StartsWith("\"No key source is named.");
        await Assert.That(entry.Text).EndsWith("Stopping with exit code 2.");
        await Assert.That(entry.Level).IsEqualTo("error");
        await Assert.That(entry.Source).IsEqualTo("Cogito.Supervisor.Host");
        await Assert.That(entry.Log).IsEqualTo("supervisor");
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

    private string Recent()
    {
        var path = Cogito.Supervisor.Host.Logs.RecentLog.PathIn(this.Logs);
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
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
