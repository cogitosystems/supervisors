using System.Globalization;
using System.Text;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host.Logs;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Cogito.Supervisor.Host.Tests.Logs;

// The supervisor's own recent log (feature 0089 R1 to R3, ADR-0099), written by the sink SupervisorProgram adds, through
// a real Serilog logger in a temporary folder, and read back newest first.
public sealed class RecentLogTests : IDisposable
{
    private readonly string logs = Path.Combine(Path.GetTempPath(), "cogito-supervisor-recent-" + Guid.NewGuid().ToString("N"));

    private RecentLog Recent => new(this.logs);

    private string Folder => Path.GetDirectoryName(RecentLog.PathIn(this.logs))!;

    public void Dispose()
    {
        if (Directory.Exists(this.logs))
        {
            Directory.Delete(this.logs, recursive: true);
        }
    }

    // R1: it is supervisor.json in logs/recent
    [Test]
    public async Task ItIsWrittenInTheRecentFolder()
    {
        await Assert.That(RecentLog.PathIn(this.logs)).IsEqualTo(Path.Combine(this.logs, "recent", "supervisor.json"));
    }

    // R2: each level as the protocol names it, the source when there is one
    [Test]
    public async Task EachEntryHasItsTimeLevelAndSource()
    {
        using (var logger = this.Logger(LogEventLevel.Verbose))
        {
            logger.ForContext(Constants.SourceContextPropertyName, "Cogito.Supervisor.Host.Work.WorkService").Information("Enrolled as node {Node}", "N");
            logger.Verbose("verbose");
            logger.Debug("debug");
            logger.Warning("warning");
            logger.Error("error");
            logger.Fatal("fatal");
        }

        var entries = this.Recent.Latest(RecentLog.ReadBytes);

        await Assert.That(entries.Select(entry => entry.Level ?? "(none)")).IsEquivalentTo(
            ["information", "debug", "debug", "warning", "error", "fatal"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(entries[0].Text).IsEqualTo("Enrolled as node \"N\"");
        await Assert.That(entries[0].Source).IsEqualTo("Cogito.Supervisor.Host.Work.WorkService");
        await Assert.That(entries[0].Log).IsEqualTo("supervisor");
        await Assert.That(entries[0].Cut).IsFalse();
        await Assert.That(entries[1].Source).IsNull();
        await Assert.That(DateTimeOffset.UtcNow - entries[0].Time).IsLessThan(TimeSpan.FromDays(1));
    }

    // Scenario: An exception is part of its entry
    [Test]
    public async Task AnExceptionFollowsTheMessageOnANewLine()
    {
        Exception thrown;
        try
        {
            throw new InvalidOperationException("The store didn't open.");
        }
        catch (InvalidOperationException exception)
        {
            thrown = exception;
        }

        using (var logger = this.Logger())
        {
            logger.Error(thrown, "Deploying failed");
        }

        var entry = this.Recent.Latest(RecentLog.ReadBytes).Single();

        await Assert.That(entry.Level).IsEqualTo("error");
        await Assert.That(entry.Text).IsEqualTo("Deploying failed\n" + thrown);
        await Assert.That(entry.Text.Split('\n').Length).IsGreaterThanOrEqualTo(3);
    }

    // Scenario: A long entry is cut
    [Test]
    public async Task ALongEntryKeepsItsFirst16KiB()
    {
        var message = string.Concat(Enumerable.Repeat("é", 20 * 1024));
        using (var logger = this.Logger())
        {
            logger.Information("{Text:l}", message);
        }

        var entry = this.Recent.Latest(RecentLog.ReadBytes).Single();

        await Assert.That(entry.Cut).IsTrue();
        await Assert.That(Encoding.UTF8.GetByteCount(entry.Text)).IsEqualTo(RecentLog.MaxTextBytes);
        await Assert.That(message).StartsWith(entry.Text);
    }

    [Test]
    [Arguments("")]
    [Arguments("{\"Timestamp\":\"2026-12-24T10:00:00+00:00\",\"Level\":\"Information\",\"RenderedMessage\":\"cut off")]
    [Arguments("[1, 2]")]
    [Arguments("{\"Level\":\"Information\",\"RenderedMessage\":\"no time\"}")]
    public async Task ALineThatDoesNotParseIsNoEntry(string line)
    {
        await Assert.That(RecentLog.Parse(line)).IsNull();
    }

    // Scenario: A partly written line is skipped
    [Test]
    public async Task APartlyWrittenLastLineIsSkipped()
    {
        using (var logger = this.Logger())
        {
            logger.Information("first");
            logger.Information("second");
        }

        File.AppendAllText(RecentLog.PathIn(this.logs), "{\"Timestamp\":\"2026-12-24T10:00:00+00:00\",\"Level\":\"Inf");

        var entries = this.Recent.Latest(RecentLog.ReadBytes);

        await Assert.That(entries.Select(entry => entry.Text)).IsEquivalentTo(["first", "second"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Scenario: A new container has nothing yet
    [Test]
    public async Task NoFolderIsNoEntries()
    {
        await Assert.That(this.Recent.Latest(RecentLog.ReadBytes)).IsEmpty();
    }

    [Test]
    public async Task AFolderWithNoFilesIsNoEntries()
    {
        Directory.CreateDirectory(this.Folder);

        await Assert.That(this.Recent.Latest(RecentLog.ReadBytes)).IsEmpty();
    }

    // Scenario: The recent log stays within 10 MiB; R3: newest first across the rolled files, within the budget, oldest first
    [Test]
    public async Task ItRollsAtOneMiBKeepsTenFilesAndIsReadNewestFirstWithinItsBudget()
    {
        var line = new string('x', 1000);
        const int Count = 12 * 1024;
        using (var logger = this.Logger())
        {
            for (var at = 0; at < Count; at++)
            {
                logger.Information("{At:D5} {Line:l}", at, line);
            }
        }

        var files = Directory.GetFiles(this.Folder);
        await Assert.That(files.Length).IsEqualTo(RecentLog.Files);
        // the sink rolls once a file has reached its limit, so a file is at most the limit and the line that reached it
        await Assert.That(files.Max(file => new FileInfo(file).Length)).IsLessThanOrEqualTo(RecentLog.FileBytes + 4 * 1024);

        var entries = this.Recent.Latest(RecentLog.ReadBytes);

        await Assert.That(entries[^1].Text).StartsWith($"{Count - 1:D5} ");
        await Assert.That(entries.Select(entry => int.Parse(entry.Text[..5], CultureInfo.InvariantCulture)))
            .IsEquivalentTo(Enumerable.Range(Count - entries.Count, entries.Count), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var size = entries.Sum(entry => ConnectionClient.LogEntrySize(entry) + 1);
        await Assert.That(size).IsLessThanOrEqualTo(RecentLog.ReadBytes);
        await Assert.That(size + ConnectionClient.LogEntrySize(entries[0]) + 1).IsGreaterThan(RecentLog.ReadBytes);
    }

    // R3: read while the sink holds the file open and keeps writing it
    [Test]
    public async Task AFileBeingWrittenIsRead()
    {
        using var logger = this.Logger();
        logger.Information("written");

        var entries = this.Recent.Latest(RecentLog.ReadBytes);
        logger.Information("after");

        await Assert.That(entries.Single().Text).IsEqualTo("written");
        await Assert.That(this.Recent.Latest(RecentLog.ReadBytes).Select(entry => entry.Text))
            .IsEquivalentTo(["written", "after"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private Logger Logger(LogEventLevel level = LogEventLevel.Information) =>
        RecentLog.Writing(new LoggerConfiguration().MinimumLevel.Is(level), this.logs).CreateLogger();
}
