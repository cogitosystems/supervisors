using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>Sizes come from AWS, read at most once a day per region (R3).</summary>
public sealed class AwsSizesTests
{
    private readonly FakeAwsCloud cloud = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

    public AwsSizesTests()
    {
        this.cloud.Types["eu-west-1"] =
        [
            new AwsType(new ProviderType("t3.medium", new SizeSpecification(2, 4096, 64, null, "x64", "linux")), NitroTpm2: false, Uefi: true),
            new AwsType(new ProviderType("t4g.medium", new SizeSpecification(2, 4096, 64, null, "arm64", "linux")), NitroTpm2: true, Uefi: true),
        ];
    }

    // Scenario: Sizes come from AWS, read once a day
    [Test]
    public async Task TheCatalogueComposedTwiceWithinADayAsksAwsOnce()
    {
        var sizes = new AwsSizes(this.cloud, this.time);
        var catalogue = new CatalogueOptions(
        [
            new ConfiguredEnvironment("eu-west-1", null, null, [new ConfiguredSize("small", null, null, "t3.medium", false), new ConfiguredSize("arm", null, null, "t4g.medium", true)]),
        ]);

        ComposedCatalogue composed = null!;
        for (var time = 0; time < 2; time++)
        {
            composed = CatalogueComposer.Compose([new DeclaredEnvironment(catalogue.Environments[0], Locations.OfScope("test", "eu-west-1"), await sizes.GetAsync("eu-west-1", CancellationToken.None))]);
            this.time.Advance(TimeSpan.FromHours(23));
        }

        var arm = composed.Body.Environments.Single().Sizes.Single(size => size.Key == "arm");
        await Assert.That(arm.Vcpu).IsEqualTo(2);
        await Assert.That(arm.MemoryMib).IsEqualTo(4096);
        await Assert.That(arm.DiskGib).IsEqualTo(64);
        await Assert.That(arm.Architecture).IsEqualTo("arm64");
        await Assert.That(this.cloud.TypesAsked["eu-west-1"]).IsEqualTo(1);
    }

    [Test]
    public async Task ADayLaterAwsIsAskedAgain()
    {
        var sizes = new AwsSizes(this.cloud, this.time);

        await sizes.GetAsync("eu-west-1", CancellationToken.None);
        this.time.Advance(TimeSpan.FromDays(1));
        await sizes.GetAsync("eu-west-1", CancellationToken.None);

        await Assert.That(this.cloud.TypesAsked["eu-west-1"]).IsEqualTo(2);
    }

    [Test]
    public async Task EachTypeSaysWhetherItHasATpmAndARegionAwsDoesNotKnowHasNone()
    {
        var sizes = new AwsSizes(this.cloud, this.time);

        await Assert.That((await sizes.TypeAsync("eu-west-1", "t4g.medium", CancellationToken.None))!.Tpm).IsTrue();
        await Assert.That((await sizes.TypeAsync("eu-west-1", "t3.medium", CancellationToken.None))!.Tpm).IsFalse();
        await Assert.That(await sizes.TypeAsync("eu-west-1", "t1.retired", CancellationToken.None)).IsNull();
        await Assert.That(await sizes.GetAsync("mars-north-1", CancellationToken.None)).IsEmpty();
        await Assert.That(this.cloud.TypesAsked["eu-west-1"]).IsEqualTo(1);
    }

    // NitroTPM 2.0 needs UEFI boot (ADR-0058).
    [Test]
    public async Task ATypeWithNitroTpmButNoUefiHasNoTpm() =>
        await Assert.That(new AwsType(new ProviderType("x", new SizeSpecification(2, 4096, 64, null, "x64", "linux")), NitroTpm2: true, Uefi: false).Tpm).IsFalse();
}
