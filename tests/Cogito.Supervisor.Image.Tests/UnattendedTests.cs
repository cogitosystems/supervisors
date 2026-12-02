using System.Net;
using System.Security.Cryptography;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.Image.Tests;

/// <summary>
/// The test variant's image run as a container runtime runs it, unattended (feature 0008 R1, R2, ADR-0022, ADR-0023):
/// enrolled once with its initial key, kept through restarts and new containers by its volume, waiting when refused.
/// </summary>
[RunOn(OS.Linux)]
public sealed class UnattendedTests : ImageTest
{
    // How long a container is watched to see that it keeps running and doesn't beat: several of its refusal retries.
    private static readonly TimeSpan Watched = TimeSpan.FromSeconds(10);

    [Test]
    public async Task StartedWithAnInitialKeyAloneItEnrolsIsReleasedItsStoreKeyAndBeats()
    {
        var (container, _, _) = await this.EnrolledAsync();

        await this.EventuallyAsync(() => this.SupervisorSent("heartbeat").Count(beat => beat.Taken) >= 2, "two heartbeats");
        var enrolment = this.SupervisorSent("enroll").Single(enrolment => enrolment.Taken).Body!.Value;
        await Assert.That(enrolment.GetProperty("provider").GetString()).IsEqualTo("echo-test");

        // the key source is the image's, cogito2: the stand-in released the store's key to it
        await Assert.That(this.SupervisorSent("storekey").Count(release => release.Taken)).IsEqualTo(1);
        await Assert.That((await container.StateAsync()).Running).IsTrue();
    }

    [Test]
    public async Task RestartedThreeTimesItEnrolsOnceAndBeatsAfterEach()
    {
        var (container, _, _) = await this.EnrolledAsync();

        for (var restart = 1; restart <= 3; restart++)
        {
            var since = DateTimeOffset.UtcNow;
            await container.RestartAsync();
            await this.BeatsAsync(since);
        }

        await Assert.That(this.Enrolments).IsEqualTo(1);
        await Assert.That(this.SupervisorSent("enroll").Count).IsEqualTo(1);
        await Assert.That(this.SupervisorSent("storekey").Count(release => release.Taken)).IsEqualTo(4);
    }

    [Test]
    public async Task KeyWinsOverTheInitialKey()
    {
        var (container, volume, key) = await this.EnrolledAsync();
        await container.RemoveAsync();

        // a new key makes the stand-in forget the identity enrolled: an enrolment taken from here on was made with it
        var next = this.Platform.IssueSupervisorKey();
        var since = DateTimeOffset.UtcNow;
        await this.StartAsync(volume, key, ["--key", next]);

        await this.BeatsAsync(since);
        await Assert.That(this.SupervisorSent("enroll").Count(enrolment => enrolment.Taken && enrolment.At > since)).IsEqualTo(1);
        await Assert.That(this.Platform.Supervisor.Enrolled).IsNotNull();
    }

    [Test]
    public async Task OnANewVolumeItsSpentInitialKeyIsRefusedAndItWaitsWithoutExiting()
    {
        var (first, _, key) = await this.EnrolledAsync();
        await first.RemoveAsync();

        // Its new volume makes it a new identity, which the stand-in, holding the one enrolled, can't tell from a bad
        // signature: it refuses the request for the store key, as the platform does, before the spent key could be tried.
        this.Platform.Strangers = true;
        var since = DateTimeOffset.UtcNow;
        var container = await this.StartAsync(this.NewVolume(), key);

        // refused, and asked again after its retry rather than started again by anything
        await this.EventuallyAsync(
            () => this.SupervisorSent("storekey").Count(release => release.At > since && release.Status == (int)HttpStatusCode.Unauthorized) >= 2,
            "the new identity's request for its store key refused twice");
        await Task.Delay(Watched);

        await Assert.That(await container.StateAsync()).IsEqualTo((true, 0)).Because(await container.SaidAsync());
        await Assert.That(this.SupervisorSent("heartbeat").Any(beat => beat.Taken && beat.At > since)).IsFalse();
        await Assert.That(this.SupervisorSent("enroll").Count(enrolment => enrolment.Taken)).IsEqualTo(1);
    }

    [Test]
    public async Task RefusedItStopsBeatingAndKeepsRunningAndOnceAcceptedBeatsAgain()
    {
        var (container, _, _) = await this.EnrolledAsync();

        this.Platform.Disabled = true;
        await this.EventuallyAsync(
            () => this.SupervisorSent("heartbeat").Any(beat => beat.Status == (int)HttpStatusCode.Forbidden), "a heartbeat refused");
        var refused = this.SupervisorSent("heartbeat").First(beat => beat.Status == (int)HttpStatusCode.Forbidden).At;
        await Task.Delay(Watched);

        await Assert.That(this.SupervisorSent("heartbeat").Any(beat => beat.Taken && beat.At > refused)).IsFalse();
        await Assert.That(await container.StateAsync()).IsEqualTo((true, 0)).Because(await container.SaidAsync());

        var accepted = DateTimeOffset.UtcNow;
        this.Platform.Disabled = false;
        await this.BeatsAsync(accepted);
        await Assert.That((await container.StateAsync()).Running).IsTrue();
    }

    [Test]
    public async Task ANewContainerOnItsVolumeBeatsAsTheSameSupervisorAsUser1654()
    {
        var (first, volume, _) = await this.EnrolledAsync();
        var enrolled = this.Platform.Supervisor.Enrolled;
        await first.RemoveAsync();

        var since = DateTimeOffset.UtcNow;
        var container = await this.StartAsync(volume);

        await this.BeatsAsync(since);
        await Assert.That(this.Enrolments).IsEqualTo(1);
        await Assert.That(this.Platform.Supervisor.Enrolled).IsEqualTo(enrolled);
        await Assert.That(await container.UsersAsync()).IsEquivalentTo(["1654"]);
    }

    [Test]
    public async Task WithNoKeySourceItExitsTwoSayingOneIsRequired()
    {
        var ran = await SupervisorContainer.RunAsync(this.NewName(), this.NewVolume(), new Dictionary<string, string> { ["KeySource"] = string.Empty });

        await Assert.That(ran.ExitCode).IsEqualTo(2).Because(ran.ToString());
        await Assert.That(ran.Output + ran.Error).Contains("No key source is named");
        await Assert.That(this.Platform.Seen).IsEmpty();
    }

    [Test]
    public async Task TheBuildItReportsIsTheDigestOfThePublishedExecutable()
    {
        var (container, _, _) = await this.EnrolledAsync();

        var published = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(TestImage.Published)));
        var carried = Path.Join(Path.GetTempPath(), $"cogito-supervisor-{Guid.NewGuid():N}");
        try
        {
            await container.CopyAsync("/app/cogito-supervisor", carried);
            await Assert.That(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(carried)))).IsEqualTo(published);
        }
        finally
        {
            File.Delete(carried);
        }

        var enrolment = this.SupervisorSent("enroll").Single(enrolment => enrolment.Taken).Body!.Value;
        await Assert.That(enrolment.GetProperty("build").GetString()).IsEqualTo(published);
        var host = this.SupervisorSent("heartbeat").First(beat => beat.Taken && beat.Body!.Value.TryGetProperty("os", out _)).Body!.Value;
        await Assert.That(host.GetProperty("build").GetString()).IsEqualTo(published);
    }
}
