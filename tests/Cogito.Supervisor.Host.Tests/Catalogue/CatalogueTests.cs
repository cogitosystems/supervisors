using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Host.Tests.Catalogue;

// The catalogue a supervisor declares (feature 0244, R1 to R3; ADR-0459, ADR-0460): its configuration, the machine a
// machine-bound provider offers, and how the configuration narrows a provider's types.
public sealed class CatalogueTests
{
    private static readonly SizeSpecification Two = new(2, 4096, 40, null, "arm64", "Ubuntu 24.04");

    private static readonly SizeSpecification Four = new(4, 8192, 80, null, "arm64", "Ubuntu 24.04");

    private static readonly SizeSpecification Eight = new(8, 16384, 160, null, "x64", "Ubuntu 24.04");

    // Feature 0048, F4: a machine-bound supervisor configures no environment: its one is its machine
    [Test]
    public async Task AMachineBoundSupervisorDeclaresItsMachineAndConfiguresNothing()
    {
        var options = CatalogueOptions.Read(Configuration(), machineBound: true);

        var machine = options.Environments.Single();
        await Assert.That(machine.Region).IsNull();
        await Assert.That(machine.Sizes).IsEmpty();
    }

    // Feature 0048, F4: the settings that named environments before protocol 1.9 are refused, naming what replaces them
    [Test]
    [Arguments(true, "Catalogue:Environment", "pi-2", "Catalogue:Environment is no longer read")]
    [Arguments(false, "Catalogue:Environment", "default", "Catalogue:Environment is no longer read")]
    [Arguments(false, "Catalogue:Environments:0:Key", "westeurope", "Catalogue:Environments:0:Region")]
    public async Task TheOldSettingsAreRefusedNamingTheirReplacement(bool machineBound, string key, string value, string why)
    {
        var refusal = await Assert.That(() => CatalogueOptions.Read(Configuration((key, value)), machineBound)).Throws<CatalogueException>();

        await Assert.That(refusal!.Message).Contains(why);
    }

    [Test]
    public async Task ACloudSupervisorDeclaresTheEnvironmentsAndSizesItLists()
    {
        var options = CatalogueOptions.Read(
            Configuration(
                ("Catalogue:Environments:0:Region", "fsn1"),
                ("Catalogue:Environments:0:DisplayName", "Falkenstein"),
                ("Catalogue:Environments:0:Tier", "standard"),
                ("Catalogue:Environments:0:Sizes:0:Key", "small"),
                ("Catalogue:Environments:0:Sizes:0:DisplayName", "Small"),
                ("Catalogue:Environments:0:Sizes:0:Type", "cax11"),
                ("Catalogue:Environments:0:Sizes:1:Key", "medium"),
                ("Catalogue:Environments:0:Sizes:1:Type", "cax21"),
                ("Catalogue:Environments:0:Sizes:1:Default", "true"),
                ("Catalogue:Environments:1:Region", "nbg1")),
            machineBound: false);

        await Assert.That(options.Environments.Select(environment => environment.Region)).IsEquivalentTo(new string?[] { "fsn1", "nbg1" });
        var fsn1 = options.Environments[0];
        await Assert.That(fsn1.DisplayName).IsEqualTo("Falkenstein");
        await Assert.That(fsn1.Tier).IsEqualTo("standard");
        await Assert.That(fsn1.Sizes).IsEquivalentTo(new[]
        {
            new ConfiguredSize("small", "Small", null, "cax11", false),
            new ConfiguredSize("medium", null, null, "cax21", true),
        });
    }

    [Test]
    [Arguments("machine-bound with a list", true, "Catalogue:Environments:0:Region", "fsn1", "one environment, its machine")]
    [Arguments("cloud with none", false, "Unrelated", "x", "list at least one")]
    [Arguments("an environment with no region", false, "Catalogue:Environments:0:DisplayName", "Nowhere", "Catalogue:Environments:0:Region is ''")]
    [Arguments("a region that is not a slug", false, "Catalogue:Environments:0:Region", "West Europe", "a key is 1 to 63")]
    public async Task AConfigurationThatIsNoCatalogueSaysWhy(string what, bool machineBound, string key, string value, string why)
    {
        var refusal = await Assert.That(() => CatalogueOptions.Read(Configuration((key, value)), machineBound)).Throws<CatalogueException>();

        await Assert.That(refusal!.Message).Contains(why);
    }

    [Test]
    public async Task ARegionRepeatedOrTwoDefaultsAreRefused()
    {
        var repeated = await Assert.That(() => CatalogueOptions.Read(
            Configuration(("Catalogue:Environments:0:Region", "fsn1"), ("Catalogue:Environments:1:Region", "fsn1")),
            machineBound: false)).Throws<CatalogueException>();
        var defaults = await Assert.That(() => CatalogueOptions.Read(
            Configuration(
                ("Catalogue:Environments:0:Region", "fsn1"),
                ("Catalogue:Environments:0:Sizes:0:Key", "small"),
                ("Catalogue:Environments:0:Sizes:0:Type", "cax11"),
                ("Catalogue:Environments:0:Sizes:0:Default", "true"),
                ("Catalogue:Environments:0:Sizes:1:Key", "large"),
                ("Catalogue:Environments:0:Sizes:1:Type", "cax31"),
                ("Catalogue:Environments:0:Sizes:1:Default", "true")),
            machineBound: false)).Throws<CatalogueException>();

        await Assert.That(repeated!.Message).Contains("listed twice");
        await Assert.That(defaults!.Message).Contains("more than one size Default");
    }

    // Scenario: Configured sizes narrow the provider's types.
    [Test]
    public async Task ConfiguredSizesNarrowTheProvidersTypesAndAMissingOneIsReported()
    {
        var configured = new CatalogueOptions(
        [
            new ConfiguredEnvironment(
                "fsn1",
                "Falkenstein",
                null,
                [new ConfiguredSize("small", "Small", "standard", "a", false), new ConfiguredSize("large", "Large", null, "z", false)]),
        ]);

        var composed = Compose(configured, Types(("fsn1", [new("a", Two), new("b", Four), new("c", Eight)])));

        var fsn1 = composed.Body.Environments.Single();
        await Assert.That(fsn1.DisplayName).IsEqualTo("Falkenstein");
        await Assert.That(fsn1.Sizes.Select(size => size.Key)).IsEquivalentTo(["small"]);
        await Assert.That(fsn1.Sizes[0].Vcpu).IsEqualTo(2);
        await Assert.That(fsn1.Sizes[0].Tier).IsEqualTo("standard");
        await Assert.That(fsn1.Sizes[0].Default).IsTrue();
        await Assert.That(composed.Missing).IsEquivalentTo(["fsn1/large (z)"]);
    }

    // Scenario: With no sizes configured every type is offered.
    [Test]
    public async Task WithNoSizesConfiguredEveryTypeIsOfferedByItsNameAndTheSmallestIsTheDefault()
    {
        var configured = new CatalogueOptions([new ConfiguredEnvironment("fsn1", null, null, [])]);

        var composed = Compose(configured, Types(("fsn1", [new("Standard_B4", Four), new("Standard_B2", Two)])));

        var sizes = composed.Body.Environments.Single().Sizes;
        await Assert.That(sizes.Select(size => (size.Key, size.DisplayName))).IsEquivalentTo(new (string Key, string? DisplayName)[] { ("standard-b4", "Standard_B4"), ("standard-b2", "Standard_B2") });
        await Assert.That(sizes.Single(size => size.Default).Key).IsEqualTo("standard-b2");
        await Assert.That(composed.Missing).IsEmpty();
    }

    [Test]
    public async Task TheDefaultIsTheOneMarkedElseTheFirstListed()
    {
        var marked = new CatalogueOptions([new ConfiguredEnvironment("fsn1", null, null, [new("large", null, null, "c", false), new("small", null, null, "a", true)])]);
        var first = new CatalogueOptions([new ConfiguredEnvironment("fsn1", null, null, [new("large", null, null, "c", false), new("small", null, null, "a", false)])]);
        var types = Types(("fsn1", [new("a", Two), new("c", Eight)]));

        await Assert.That(Compose(marked, types).Body.Environments[0].Sizes.Single(size => size.Default).Key).IsEqualTo("small");
        await Assert.That(Compose(first, types).Body.Environments[0].Sizes.Single(size => size.Default).Key).IsEqualTo("large");
    }

    // Feature 0018 (ADR-0027): the type a provider deploys for an assignment's environment and size.
    [Test]
    public async Task AProviderFindsTheTypeASizeNamesOrTheDefaultsWhenNoneIsNamed()
    {
        var configured = new CatalogueOptions([new ConfiguredEnvironment("fsn1", null, null, [new("small", null, null, "cx22", false), new("large", null, null, "cx52", true)])]);
        ProviderType[] types = [new("cx22", Two), new("cx52", Eight)];

        await Assert.That(TypeOf(configured, "fsn1", "small", types)).IsEqualTo("cx22");
        await Assert.That(TypeOf(configured, "fsn1", null, types)).IsEqualTo("cx52");
    }

    [Test]
    public async Task ASizeOrEnvironmentTheCatalogueDoesNotDeclareHasNoType()
    {
        var configured = new CatalogueOptions([new ConfiguredEnvironment("fsn1", null, null, [new("small", null, null, "cx22", true)])]);
        ProviderType[] types = [new("cx22", Two)];

        await Assert.That(TypeOf(configured, "fsn1", "huge", types)).IsNull();
        await Assert.That(TypeOf(configured, "hel1", "small", types)).IsNull();
        await Assert.That(TypeOf(configured, "hel1", null, types)).IsNull();
    }

    [Test]
    public async Task AnEnvironmentWithNoSizesConfiguredOffersItsSmallestTypeByDefault()
    {
        var configured = new CatalogueOptions([new ConfiguredEnvironment("nbg1", null, null, [])]);
        ProviderType[] types = [new("cx52", Eight), new("cx22", Two)];

        await Assert.That(TypeOf(configured, "nbg1", null, types)).IsEqualTo("cx22");
        await Assert.That(TypeOf(configured, "nbg1", "cx52", types)).IsEqualTo("cx52");
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(value => KeyValuePair.Create(value.Key, (string?)value.Value))).Build();

    // the catalogue of the environments configured, each at a location of its region, with the types given by region
    private static ComposedCatalogue Compose(CatalogueOptions configured, Dictionary<string, IReadOnlyList<ProviderType>> types) =>
        CatalogueComposer.Compose([.. configured.Environments.Select(environment =>
            new DeclaredEnvironment(environment, Locations.OfScope("test", environment.Region!), types.GetValueOrDefault(environment.Region!) ?? []))]);

    // the type of a size in the environment of a region, none where none is configured, as the supervisor finds it
    private static string? TypeOf(CatalogueOptions configured, string region, string? size, ProviderType[] types) =>
        configured.Environments.FirstOrDefault(environment => environment.Region == region) is { } declared
            ? CatalogueComposer.TypeOf(declared, size, types)
            : null;

    private static Dictionary<string, IReadOnlyList<ProviderType>> Types(params (string Environment, ProviderType[] Types)[] environments) =>
        environments.ToDictionary(environment => environment.Environment, environment => (IReadOnlyList<ProviderType>)environment.Types);
}
