using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

// A machine's latest logs read when the platform asks (logs.md, feature 0088, protocol 1.15): taken on the stream's logs,
// read by the variant's machine, redacted, and answered once, signed and valid against the schema; a provider without
// logs answers failed; and the supervisor's own log, read from its recent log (feature 0089, protocol 1.16).
[RunOn(OS.Linux)]
public sealed class LogsTests : EndToEndTest
{
    // Scenario: A harness's logs are fetched and sent
    [Test]
    public async Task AnAskForAHarnesssLogsIsAnsweredWithTheMachinesLogsRedacted()
    {
        this.Start(more: ["--Echo:Machine", "true"]);
        await this.EventuallyAsync(() => this.SupervisorSent("machines/report").Any(report => report.Taken), "the supervisor holding its machine");

        var ask = this.Platform.AskForLogs(harness: "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d");

        await this.EventuallyAsync(() => this.Platform.LogsAnswers().Count == 1, "the answer to the ask");
        var answer = this.Platform.LogsAnswers().Single();
        await Assert.That(answer.GetProperty("id").GetString()).IsEqualTo(ask);
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done").Because(answer.GetRawText());
        await Assert.That(answer.GetProperty("entries")[0].GetProperty("text").GetString())
            .IsEqualTo("The store didn't open: http://mirror:[redacted]@mirror.example/");
        await Assert.That(answer.GetProperty("missing")[0].GetString()).IsEqualTo("sandbox");
    }

    // Feature 0089 (protocol 1.16): the supervisor answers with its own latest lines, from its recent log
    [Test]
    public async Task AnAskForTheSupervisorsOwnLogIsAnsweredWithItsLatestLines()
    {
        this.Start();
        await this.EventuallyAsync(() => this.SupervisorSent("preflight").Any(preflight => preflight.Taken), "the supervisor's preflight");

        var ask = this.Platform.AskForSupervisorLogs();

        await this.EventuallyAsync(() => this.Platform.LogsAnswers().Count == 1, "the answer to the ask");
        var answer = this.Platform.LogsAnswers().Single();
        await Assert.That(answer.GetProperty("id").GetString()).IsEqualTo(ask);
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done").Because(answer.GetRawText());
        await Assert.That(answer.GetProperty("missing").GetArrayLength()).IsEqualTo(0);
        var entries = answer.GetProperty("entries").EnumerateArray().ToList();
        await Assert.That(entries).IsNotEmpty();
        await Assert.That(entries.Select(entry => entry.GetProperty("log").GetString())).DoesNotContain(log => log != "supervisor");
        await Assert.That(entries.Select(entry => entry.GetProperty("text").GetString()!)).Contains(text => text.Contains("takes work with the", StringComparison.Ordinal));
    }

    // Scenario: A fork's provider without IMachineLogs
    [Test]
    public async Task AProviderWithoutLogsAnswersFailed()
    {
        this.Start();
        await this.EventuallyAsync(() => this.SupervisorSent("preflight").Any(preflight => preflight.Taken), "the supervisor's preflight");

        this.Platform.AskForLogs();

        await this.EventuallyAsync(() => this.Platform.LogsAnswers().Count == 1, "the answer to the ask");
        var answer = this.Platform.LogsAnswers().Single();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(answer.GetProperty("message").GetString()).IsEqualTo("This supervisor's provider can't read a machine's logs.");
    }
}
