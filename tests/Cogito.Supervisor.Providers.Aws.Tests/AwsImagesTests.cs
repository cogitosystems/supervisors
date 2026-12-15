using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>
/// The image a harness's instance is run from (R25, ADR-0058): Debian's AMI as it is for a type without NitroTPM, or when
/// it supports a TPM; otherwise the group's image, found or made from a copy and waited for up to 20 minutes; and the
/// group's images no longer current and unused cleaned up.
/// </summary>
public sealed class AwsImagesTests
{
    private static readonly AwsOptions Options = new(FakeAwsCloud.Group);

    private static readonly AwsType Tpm = new(new ProviderType("t4g.medium", new SizeSpecification(2, 4096, 64, null, "arm64", "linux")), NitroTpm2: true, Uefi: true);

    private static readonly AwsType NoTpm = new(new ProviderType("t3.medium", new SizeSpecification(2, 4096, 64, null, "x64", "linux")), NitroTpm2: false, Uefi: true);

    private const string Name = "cogito-eu-debian-13-arm64-ami-d13";

    private readonly FakeAwsCloud cloud = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task AnImageIsMadeFromACopyOfDebiansAmiWithItsCopyDeregistered()
    {
        this.cloud.ImagePendingReads = 3;

        var chosen = await this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None));

        var image = this.cloud.Images.Values.Single();
        await Assert.That(image.Name).IsEqualTo(Name);
        await Assert.That(image.SourceImageId).IsEqualTo("ami-d13");
        await Assert.That(chosen).IsEqualTo(new ChosenImage(image.ImageId, Tpm: true));
        await Assert.That(this.cloud.Copied).IsEquivalentTo(["ami-d13"]);
        await Assert.That(this.cloud.Deregistered.Single().DeleteSnapshot).IsFalse();
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.RegisterTpmImageAsync))).IsGreaterThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.ImageStateAsync)));
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Made {Name} ({image.ImageId}) in eu-west-1 from ami-d13", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ATypeWithoutATpmGetsDebiansAmiAsItIs()
    {
        var chosen = await this.Images().ForAsync("eu-west-1", "x64", NoTpm, CancellationToken.None);

        await Assert.That(chosen).IsEqualTo(new ChosenImage("ami-d13x", Tpm: false));
        await Assert.That(this.cloud.Copied).IsEmpty();
    }

    // Scenario: Another supervisor of the group registered the image first
    [Test]
    public async Task AnImageAnotherSupervisorMadeIsFoundAndWaitedFor()
    {
        var made = this.cloud.AddImage("eu-west-1", Name, "ami-d13", "snap-1", ImageState.Pending);
        this.cloud.ImagePendingReads = 2;

        var chosen = await this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None));

        await Assert.That(chosen.ImageId).IsEqualTo(made.ImageId);
        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RegisterTpmImageAsync));
    }

    // A deploy that failed while the copy was made carries on from it.
    [Test]
    public async Task ACopyLeftByAnEarlierAttemptIsRegisteredNotCopiedAgain()
    {
        this.cloud.AddImage("eu-west-1", Name + "-copy", "ami-d13", "snap-1", ImageState.Available);

        await this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None));

        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(this.cloud.Images.Values.Single().Name).IsEqualTo(Name);
        await Assert.That(this.cloud.Images.Values.Single().SnapshotId).IsEqualTo("snap-1");
    }

    // Scenario: An image not yet available after 20 minutes
    [Test]
    public async Task AnImageStillPendingAfterTwentyMinutesFailsTheDeploy()
    {
        this.cloud.ImagesStayPending = true;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("is still being made after 20 minutes: nothing was run, and the next attempt goes on waiting for it");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RegisterTpmImageAsync));
    }

    [Test]
    public async Task AnImageAwsFailedToMakeFailsTheDeploy()
    {
        this.cloud.AddImage("eu-west-1", Name, "ami-d13", "snap-1", ImageState.Failed);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None));

        await Assert.That(failed!.Message).Contains("AWS failed to make group eu's image");
    }

    // Scenario: Images no longer current and unused are removed
    [Test]
    public async Task ImagesNoLongerCurrentAndUnusedAreRemovedWhenAnImageIsMade()
    {
        var old = this.cloud.AddImage("eu-west-1", "cogito-eu-debian-13-arm64-ami-d12", "ami-d12", "snap-12", ImageState.Available);
        var used = this.cloud.AddImage("eu-west-1", "cogito-eu-debian-13-arm64-ami-d11", "ami-d11", "snap-11", ImageState.Available);
        this.cloud.Add(Guid.NewGuid().ToString("N"), InstanceState.Stopped, image: used.ImageId);

        await this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None));

        await Assert.That(this.cloud.Deregistered).Contains((old.ImageId, true));
        await Assert.That(this.cloud.Images.ContainsKey(old.ImageId)).IsFalse();
        await Assert.That(this.cloud.Images.ContainsKey(used.ImageId)).IsTrue();
        await Assert.That(this.cloud.Images.Values.Any(image => image.Name == Name)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Deleted cogito-eu-debian-13-arm64-ami-d12 ({old.ImageId}) in eu-west-1, with its snapshot snap-12", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ImagesAreCleanedAtMostOnceADayWhenNoneIsMade()
    {
        var current = this.cloud.AddImage("eu-west-1", Name, "ami-d13", "snap-13", ImageState.Available);
        var images = this.Images();

        await images.ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None);
        this.cloud.AddImage("eu-west-1", "cogito-eu-debian-13-arm64-ami-d12", "ami-d12", "snap-12", ImageState.Available);
        await images.ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None);
        var sameDay = this.cloud.Deregistered.Count;
        this.time.Advance(TimeSpan.FromDays(1));
        await images.ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None);

        await Assert.That(sameDay).IsEqualTo(0);
        await Assert.That(this.cloud.Deregistered.Count).IsEqualTo(1);
        await Assert.That(this.cloud.Images.ContainsKey(current.ImageId)).IsTrue();
    }

    // Feature 0073 R3: aws waits for the group's image, made by another deploy
    [Test]
    public async Task AWaitForAnImageBeingMadeIsReportedOnceBeforeIt()
    {
        this.cloud.AddImage("eu-west-1", Name, "ami-d13", "snap-13", ImageState.Pending);
        this.cloud.ImagePendingReads = 3;
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Pumped(this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None, work));

        await Assert.That(work.Reports).IsEquivalentTo(
            [(MachinePhases.Provisioning, (string?)$"Waiting up to 20 minutes for group {FakeAwsCloud.Group}'s image {Name} in eu-west-1, copied from Debian 13's ami-d13, with NitroTPM.")]);
    }

    // Feature 0073 R3: an image available at once, or Debian's own, reports nothing
    [Test]
    public async Task AnImageAvailableAtOnceOrDebiansOwnReportsNothing()
    {
        this.cloud.AddImage("eu-west-1", Name, "ami-d13", "snap-13", ImageState.Available);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Images().ForAsync("eu-west-1", "arm64", Tpm, CancellationToken.None, work);
        await this.Images().ForAsync("eu-west-1", "x64", NoTpm, CancellationToken.None, work);

        await Assert.That(work.Reports).IsEmpty();
    }

    private AwsImages Images() => new(this.cloud, Options, this.logger, this.time);

    private async Task<T> Pumped<T>(Task<T> acting)
    {
        while (!acting.IsCompleted)
        {
            this.time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }

        return await acting;
    }
}
