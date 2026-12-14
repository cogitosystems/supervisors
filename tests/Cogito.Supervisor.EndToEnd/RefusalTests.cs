using System.Net;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>A supervisor that is refused, or can't start, says why and ends with its code (refusals.md).</summary>
[RunOn(OS.Linux)]
public sealed class RefusalTests : EndToEndTest
{
    [Test]
    public async Task RefusedAtEnrolmentItExitsWithTheRefusalsCodeSayingWhy()
    {
        const string detail = "Its environment is of kind local, so a supervisor of kind echo-test can't join it.";
        this.Platform.RefuseEnrolment(HttpStatusCode.Conflict, "urn:cogito2:supervisor:kind", detail);

        var run = this.Start();

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(4).Because(run.Said());
        await Assert.That(run.Said()).Contains(detail);
    }

    // Feature 0048, F9: refused for the plan limit at enrolment, it exits 3 saying why and what to do (ADR-0067)
    [Test]
    public async Task RefusedForThePlanLimitItExitsThreeSayingWhy()
    {
        this.Platform.RefuseEnrolment(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:plan-limit", "The account's plan allows 1 supervisor.");

        var run = this.Start();

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(3).Because(run.Said());
        await Assert.That(run.Said()).Contains("the account's plan allows no more supervisors");
    }

    // Feature 0052, F2-F3: refused by the plan for its kind or its build, it exits 3 saying why and what to do (ADR-0073)
    [Test]
    [Arguments("urn:cogito2:supervisor:kind-not-offered", "the account's plan does not offer this supervisor's kind", "run a kind it offers")]
    [Arguments("urn:cogito2:supervisor:not-official", "this is not an official build", "an official release of this supervisor, or change the plan")]
    public async Task RefusedByThePlanItExitsThreeSayingWhy(string type, string reason, string remedy)
    {
        this.Platform.RefuseEnrolment(HttpStatusCode.Forbidden, type, "The account's plan doesn't admit this supervisor.");

        var run = this.Start();

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(3).Because(run.Said());
        await Assert.That(run.Said()).Contains(reason);
        await Assert.That(run.Said()).Contains(remedy);
    }

    // Feature 0016: a catalogue refused for its kind's behaviour is final for that catalogue, and the supervisor carries on.
    [Test]
    public async Task RefusedAtItsCatalogueForItsKindItSaysWhyOnceAndKeepsRunning()
    {
        const string detail = "Environment echo was created by a supervisor that reports machine_bound true; this one reports false.";
        this.Platform.RefuseCatalogue(HttpStatusCode.Conflict, "urn:cogito2:supervisor:kind", detail);

        var run = this.Start();

        await this.EventuallyAsync(() => this.SupervisorSent("catalogue").Count > 0, "the supervisor's catalogue");
        var refused = DateTimeOffset.UtcNow;
        await this.EventuallyAsync(() => this.Logged().Contains(detail, StringComparison.Ordinal), "the refusal's detail logged");

        // it keeps beating, and neither sends the catalogue nor says why again. The heartbeat enrols it while the
        // catalogue service starts, so a catalogue sent before the enrolment was taken is answered a plain 409 and sent
        // again: only those sent once it was enrolled reach the refusal.
        await this.BeatsAsync(refused + Heartbeat * 3);
        await Assert.That(run.HasExited).IsFalse().Because(run.Said());
        var enrolled = this.SupervisorSent("enroll").First(enrol => enrol.Taken).At;
        var catalogues = this.SupervisorSent("catalogue");
        await Assert.That(catalogues.Count(catalogue => catalogue.At > enrolled)).IsEqualTo(1)
            .Because(string.Join('\n', catalogues) + '\n' + run.Said());
        var logged = this.Logged();
        await Assert.That(logged.Split('\n').Count(line => line.Contains(detail, StringComparison.Ordinal))).IsEqualTo(1).Because(logged);
        await Assert.That(logged).Contains($"[ERR] Supervisor {this.Platform.Supervisor.Id}'s catalogue was refused for its kind: {detail}");
        await Assert.That(await run.StopAsync()).IsEqualTo(0).Because(run.Said());
    }

    // what the supervisor logged: its log files, in its data folder, as they are now
    private string Logged()
    {
        var logs = Path.Join(this.Data, "logs");
        if (!Directory.Exists(logs))
        {
            return string.Empty;
        }

        return string.Concat(Directory.GetFiles(logs).Order(StringComparer.Ordinal).Select(file =>
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }));
    }

    [Test]
    public async Task WithoutItsHarnessesFolderItExitsOneAndSaysSo()
    {
        var run = this.Run(["--data", this.Data, "--key-source", "cogito2", "--key", this.Platform.IssueSupervisorKey()]);

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(1).Because(run.Said());
        await Assert.That(run.Said()).Contains("needs --harnesses <folder>");
        await Assert.That(this.Platform.Seen).IsEmpty();
    }
}
