using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>Work (work.md): a harness deployed that connects, and its plan followed, restarted and updated.</summary>
[RunOn(OS.Linux)]
public sealed class WorkTests : EndToEndTest
{
    [Test]
    public async Task AHarnessDeployedIsAGatewayThatConnects()
    {
        this.Start();

        var harness = await this.DeployAsync();

        var phases = this.Platform.Reports(harness).Select(report => report.GetProperty("phase").GetString()).ToList();
        await Assert.That(phases).Contains("provisioning");
        await Assert.That(phases[^1]).IsEqualTo("started");
        await Assert.That(this.SupervisorSent("work/key").Count(release => release.Taken)).IsEqualTo(1);
        await Assert.That(this.GatewaySent(harness, "enroll").Count(enrolment => enrolment.Taken)).IsEqualTo(1);
        await Assert.That(this.GatewayOf(harness)).IsNotNull();
        await Assert.That(this.RuntimeOf(harness)).IsNotNull();
    }

    // feature 0087 R1 to R3: each program the deploy runs (the echo provider's connect and start, standing for Setup's
    // targets) is a step of its attempt, sent signed and numbered from 1
    [Test]
    public async Task ADeploySendsItsStepsInOrder()
    {
        this.Start();

        var harness = await this.DeployAsync();

        await this.EventuallyAsync(() => this.Platform.Steps(harness).Any(step => step.Body!.Value.GetProperty("name").GetString() == "gateway start"), "the start's step");
        var steps = this.Platform.Steps(harness).Select(step => step.Body!.Value).ToList();
        await Assert.That(steps.Select(step => step.GetProperty("number").GetInt32())).IsEquivalentTo(Enumerable.Range(1, steps.Count), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps.All(step => step.GetProperty("work").GetString() == "harness" && step.GetProperty("kind").GetString() == "program")).IsTrue();
        await Assert.That(steps.All(step => step.GetProperty("outcome").GetString() == "done")).IsTrue();
        await Assert.That(steps.Select(step => step.GetProperty("name").GetString()!)).IsEquivalentTo(["gateway connect", "gateway start"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps[0].GetProperty("arguments").GetString()).EndsWith("/data --key - --key-source cogito2");
        await Assert.That(this.Platform.Steps(harness).All(step => step.Taken)).IsTrue();
    }

    // feature 0087 R10: a platform before 1.14 answers the attempt's first step 404, and is sent no more of it
    [Test]
    public async Task APlatformThatKnowsNoStepsIsSentOneAnAttempt()
    {
        this.Platform.KnowNoSteps();
        this.Start();

        var harness = await this.DeployAsync();

        // the deploy has ended and its gateway beaten: the steps the attempt recorded after its first went nowhere
        await Assert.That(this.Platform.Steps(harness).Count).IsEqualTo(1);
    }

    // Scenario: A supervisor that holds no keys refuses supervisor custody (feature 0031 R2)
    [Test]
    public async Task SupervisorCustodyIsRefusedByAKindThatHoldsNoKeys()
    {
        this.Platform.Release(EchoBundle.Version, await EchoBundle.PathAsync(), EchoBundle.Sha256);
        this.Start();

        var harness = this.Platform.NewHarness();
        var ended = await this.EndedAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version, custody: "supervisor"));

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(ended.GetProperty("message").GetString()).Contains("holds no keys");
        await Assert.That(this.SupervisorSent("work/key")).IsEmpty();
        await Assert.That(this.GatewaySent(harness, "enroll")).IsEmpty();
    }

    // Scenario: key_of under cogito2 custody is refused (feature 0036 R2)
    [Test]
    public async Task KeyOfUnderCogito2CustodyIsRefused()
    {
        this.Platform.Release(EchoBundle.Version, await EchoBundle.PathAsync(), EchoBundle.Sha256);
        this.Start();

        var harness = this.Platform.NewHarness();
        var archived = Guid.NewGuid().ToString("N");
        var ended = await this.EndedAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version, custody: "cogito2", keyOf: archived));

        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(ended.GetProperty("message").GetString())
            .IsEqualTo($"Harness {harness}'s key_of names a key its supervisor holds, but its custody is cogito2; nothing was done.");
        await Assert.That(this.SupervisorSent("work/key")).IsEmpty();
        await Assert.That(this.GatewaySent(harness, "enroll")).IsEmpty();
    }

    // Scenario: No custody is Cogito²'s; and cogito2 named is the same
    [Test]
    public async Task Cogito2CustodyDeploysAsBefore()
    {
        this.Platform.Release(EchoBundle.Version, await EchoBundle.PathAsync(), EchoBundle.Sha256);
        this.Start();

        var harness = this.Platform.NewHarness();
        await this.DoneAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version, custody: "cogito2"), "started");
    }

    [Test]
    public async Task ItFollowsThePlan()
    {
        this.Start();
        var harness = await this.DeployAsync();
        var gateway = this.GatewayOf(harness)!.Value;
        var runtime = this.RuntimeOf(harness)!.Value;

        // stopped: the gateway says goodbye, and its processes end
        await this.DoneAsync(this.Platform.Assign(harness, "stop", EchoBundle.Version, run: "stopped"), "stopped");
        await this.EventuallyAsync(() => this.GatewaySent(harness, "goodbye").Any(goodbye => goodbye.Taken), "the gateway's goodbye");
        await Assert.That(Leftovers.RunsFrom(gateway, this.FolderOf(harness))).IsFalse();
        await Assert.That(Leftovers.RunsFrom(runtime, this.FolderOf(harness))).IsFalse();

        // running again: it beats again
        var since = DateTimeOffset.UtcNow;
        await this.DoneAsync(this.Platform.Assign(harness, "start", EchoBundle.Version), "started");
        await this.BeatsAsync(since, harness);
        gateway = this.GatewayOf(harness)!.Value;
        runtime = this.RuntimeOf(harness)!.Value;

        // no longer assigned: its processes end, and its folder is gone
        await this.DoneAsync(this.Platform.Assign(harness, "remove", EchoBundle.Version, run: "absent"), "gone");
        await Assert.That(Leftovers.RunsFrom(gateway, this.Harnesses)).IsFalse();
        await Assert.That(Leftovers.RunsFrom(runtime, this.Harnesses)).IsFalse();
        await Assert.That(Directory.Exists(this.FolderOf(harness))).IsFalse();
    }

    [Test]
    public async Task ARestartIsANewProcess()
    {
        this.Start();
        var harness = await this.DeployAsync();
        var gateway = this.GatewayOf(harness)!.Value;

        var since = DateTimeOffset.UtcNow;
        await this.DoneAsync(this.Platform.Assign(harness, "restart", EchoBundle.Version, generation: 2), "started");

        await this.BeatsAsync(since, harness);
        var restarted = this.GatewayOf(harness);
        await Assert.That(restarted).IsNotNull();
        await Assert.That(restarted!.Value).IsNotEqualTo(gateway);
        await Assert.That(Leftovers.RunsFrom(gateway, this.FolderOf(harness))).IsFalse();
    }

    [Test]
    public async Task AnUpdateRunsTheNewVersionOnTheSameData()
    {
        this.Start();
        var harness = await this.DeployAsync();

        // 1.0.1 is echo 1.0.0's bundle at another address: what's checked is where it runs from
        this.Platform.Release("1.0.1", await EchoBundle.PathAsync(), EchoBundle.Sha256);
        var since = DateTimeOffset.UtcNow;
        await this.DoneAsync(this.Platform.Assign(harness, "update", "1.0.1"), "started");

        await this.BeatsAsync(since, harness);
        var gateway = this.GatewayOf(harness);
        await Assert.That(gateway).IsNotNull();
        await Assert.That(Leftovers.ExecutableOf(gateway!.Value)).StartsWith(Path.Join(this.FolderOf(harness), "versions", "1.0.1") + "/");
        await Assert.That(this.GatewaySent(harness, "enroll").Count(enrolment => enrolment.Taken)).IsEqualTo(1);
        await Assert.That(this.SupervisorSent("work/key").Count(release => release.Taken)).IsEqualTo(1);
    }
}
