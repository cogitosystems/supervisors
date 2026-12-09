using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>Sizes come from Azure, read at most once a day per region (R3, smaller choice 8).</summary>
public sealed class AzureSizesTests
{
    private readonly FakeAzureCloud cloud = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));

    public AzureSizesTests()
    {
        this.cloud.Sizes["westeurope"] =
        [
            new ProviderType("Standard_B2s", new SizeSpecification(2, 4096, 64, null, "x64", "linux")),
            new ProviderType("Standard_D4ps_v5", new SizeSpecification(4, 16384, 64, null, "arm64", "linux")),
        ];
    }

    // Scenario: Sizes come from Azure, read once a day
    [Test]
    public async Task TheCatalogueComposedTwiceWithinADayAsksAzureOnce()
    {
        var sizes = new AzureSizes(this.cloud, this.time);
        var catalogue = new CatalogueOptions(
        [
            new ConfiguredEnvironment("westeurope", null, null, [new ConfiguredSize("small", null, null, "Standard_B2s", false), new ConfiguredSize("large", null, null, "Standard_D4s_v5", true)]),
        ]);

        ComposedCatalogue composed = null!;
        for (var time = 0; time < 2; time++)
        {
            composed = CatalogueComposer.Compose([new DeclaredEnvironment(catalogue.Environments[0], Locations.OfScope("test", "westeurope"), await sizes.GetAsync("westeurope", CancellationToken.None))]);
            this.time.Advance(TimeSpan.FromHours(23));
        }

        var small = composed.Body.Environments.Single().Sizes.Single(size => size.Key == "small");
        await Assert.That(small.Vcpu).IsEqualTo(2);
        await Assert.That(small.MemoryMib).IsEqualTo(4096);
        await Assert.That(small.DiskGib).IsEqualTo(64);
        await Assert.That(small.Architecture).IsEqualTo("x64");
        await Assert.That(this.cloud.SizesAsked["westeurope"]).IsEqualTo(1);
    }

    [Test]
    public async Task ADayLaterAzureIsAskedAgain()
    {
        var sizes = new AzureSizes(this.cloud, this.time);

        await sizes.GetAsync("westeurope", CancellationToken.None);
        this.time.Advance(TimeSpan.FromDays(1));
        await sizes.GetAsync("westeurope", CancellationToken.None);

        await Assert.That(this.cloud.SizesAsked["westeurope"]).IsEqualTo(2);
    }

    [Test]
    public async Task EachRegionIsReadOnItsOwnAndOneAzureDoesNotKnowHasNone()
    {
        var sizes = new AzureSizes(this.cloud, this.time);

        await Assert.That(await sizes.GetAsync("westeurope", CancellationToken.None)).Count().IsEqualTo(2);
        await Assert.That(await sizes.GetAsync("atlantis", CancellationToken.None)).IsEmpty();
        await Assert.That(this.cloud.SizesAsked["atlantis"]).IsEqualTo(1);
    }
}
