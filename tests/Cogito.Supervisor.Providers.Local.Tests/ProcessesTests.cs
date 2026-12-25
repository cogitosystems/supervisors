namespace Cogito.Supervisor.Providers.Local.Tests;

// The machine's processes run to their end (feature 0087 R6, ADR-0094): a process that outlives its timeout is killed and
// answers what it wrote until then, timed out; one the caller stops is still the caller's to report.
public sealed class ProcessesTests
{
    [Test]
    public async Task AProcessThatOutlivesItsTimeoutAnswersWhatItWrote()
    {
        var result = await new Processes().RunAsync(Shell, [WritesThenWaits], Directory.GetCurrentDirectory(), null, TimeSpan.FromSeconds(5), CancellationToken.None);

        await Assert.That(result.TimedOut).IsTrue();
        await Assert.That(result.ExitCode).IsEqualTo(-1);
        await Assert.That(result.Output).Contains("started");
        await Assert.That(result.Output).Contains("on error");
    }

    [Test]
    public async Task AProcessThatEndsAnswersItsCodeAndOutput()
    {
        var result = await new Processes().RunAsync(Shell, [OperatingSystem.IsWindows() ? "echo done& exit 3" : "echo done; exit 3"], Directory.GetCurrentDirectory(), null, Waits, CancellationToken.None);

        await Assert.That(result).IsEqualTo(new ProcessResult(3, "done"));
    }

    [Test]
    public async Task AProcessTheCallerStopsIsTheCallersToReport()
    {
        using var stopping = new CancellationTokenSource();
        var running = new Processes().RunAsync(Shell, [WritesThenWaits], Directory.GetCurrentDirectory(), null, Waits, stopping.Token);

        await stopping.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => running);
    }

    // longer than any test waits: only a failure reaches it
    private static readonly TimeSpan Waits = TimeSpan.FromMinutes(3);

    private static ProgramFile Shell => OperatingSystem.IsWindows() ? new("cmd.exe", ["/c"]) : new("/bin/sh", ["-c"]);

    // writes to both streams, then never ends by itself
    private static string WritesThenWaits => OperatingSystem.IsWindows()
        ? "echo started& echo on error 1>&2& ping -n 100000 127.0.0.1 >nul"
        : "echo started; echo on error >&2; exec sleep 100000";
}
