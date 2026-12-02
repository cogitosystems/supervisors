using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>What a supervisor and its harnesses outlast: the platform away, the supervisor's own end, and what they don't know.</summary>
[RunOn(OS.Linux)]
public sealed class ResilienceTests : EndToEndTest
{
    [Test]
    public async Task ThePlatformAwayChangesNothingAndBeatsResume()
    {
        this.Start();
        var harness = await this.DeployAsync();
        var gateway = this.GatewayOf(harness);
        var runtime = this.RuntimeOf(harness);

        this.Platform.Away = true;
        await Task.Delay(Heartbeat * 3);
        this.Platform.Away = false;
        var since = DateTimeOffset.UtcNow;

        await this.BeatsAsync(since);
        await this.BeatsAsync(since, harness);
        await Assert.That(this.GatewayOf(harness)).IsEqualTo(gateway);
        await Assert.That(this.RuntimeOf(harness)).IsEqualTo(runtime);
    }

    [Test]
    public async Task AHarnessOutlivesItsSupervisor()
    {
        var run = this.Start();
        var harness = await this.DeployAsync();
        var gateway = this.GatewayOf(harness);

        await run.KillAsync();
        var since = DateTimeOffset.UtcNow;
        await this.BeatsAsync(since, harness);
        this.Start(withKey: false);

        // the platform assigns it again, as it does a harness it has not heard of from its supervisor: found running, it's left be
        await this.DoneAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version), "started");
        await this.BeatsAsync(DateTimeOffset.UtcNow, harness);
        await Assert.That(this.GatewayOf(harness)).IsEqualTo(gateway);
        await Assert.That(this.SupervisorSent("work/key").Count(release => release.Taken)).IsEqualTo(1);
    }

    [Test]
    public async Task WhatTheProtocolDoesNotNameIsIgnored()
    {
        this.Platform.Unknowns = true;
        this.Start();

        var harness = await this.DeployAsync();

        await Assert.That(this.GatewayOf(harness)).IsNotNull();
        await this.BeatsAsync(DateTimeOffset.UtcNow);
    }

    [Test]
    public async Task StoppedItSaysGoodbyeAndItsHarnessesCarryOn()
    {
        var run = this.Start();
        var harness = await this.DeployAsync();
        var gateway = this.GatewayOf(harness);

        await Assert.That(await run.StopAsync()).IsEqualTo(0).Because(run.Said());

        await Assert.That(this.SupervisorSent("goodbye").Count(goodbye => goodbye.Taken)).IsEqualTo(1);
        await this.BeatsAsync(DateTimeOffset.UtcNow, harness);
        await Assert.That(this.GatewayOf(harness)).IsEqualTo(gateway);
    }
}
