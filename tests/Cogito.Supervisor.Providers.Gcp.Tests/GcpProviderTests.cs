using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>
/// The gcp provider's actions (R4 to R16) against a fake Google Cloud whose VMs run a fake Setup over a fake SSH: a VM per
/// harness, found by its label and refused when only named for it, made in its region's first zone with capacity and
/// never outside the region (ADR-0072), behind the region's NAT, waited for until it can be logged in to and its bootstrap
/// is done, started before Setup runs and stopped when its harness is left stopped, and deleted to remove it; the
/// connection key on SSH's standard input and a held store key sealed to the install key Setup makes (R14, ADR-0056).
/// </summary>
public sealed class GcpProviderTests
{
    internal static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment(
            "europe-west6",
            null,
            null,
            [
                new ConfiguredSize("small", null, null, "e2-standard-2", true),
                new ConfiguredSize("arm", null, null, "t2a-standard-2", false),
                new ConfiguredSize("gone", null, null, "n1-retired", false),
            ]),
    ]);

    private static readonly GcpOptions Options = new(FakeGcpCloud.Project);

    private readonly FakeGcpCloud cloud = new();
    private readonly FakeSsh ssh = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
    private readonly OsLoginKeys keys;

    public GcpProviderTests()
    {
        this.keys = new OsLoginKeys(this.cloud, this.logger, this.time);
        this.cloud.HostKeyOf = this.ssh.HostKeyOf;
        this.cloud.Types["europe-west6"] =
        [
            new GcpType(new ProviderType("e2-standard-2", new SizeSpecification(2, 8192, 64, null, "x64", "linux")), ["europe-west6-a", "europe-west6-b", "europe-west6-c"]),
            new GcpType(new ProviderType("t2a-standard-2", new SizeSpecification(2, 8192, 64, null, "arm64", "linux")), ["europe-west6-b"]),
        ];
    }

    private static string Name => Assignments.Vm;

    private static string Secret => $"harness-{Assignments.Harness}";

    // Scenario: A deploy makes a private VM and installs the harness
    [Test]
    public async Task ADeployMakesAPrivateVmAndInstallsTheHarness()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        var (request, zone) = this.cloud.Created.Single();
        await Assert.That(zone).IsEqualTo("europe-west6-a");
        await Assert.That(request.Type).IsEqualTo("e2-standard-2");
        await Assert.That(request.Region).IsEqualTo("europe-west6");
        await Assert.That(request.UserData).Contains(Assignments.Address("1.2.0", "linux-x64"));
        await Assert.That(request.UserData).DoesNotContain(FakeWork.Key);
        var vm = this.cloud.Vms[Name];
        await Assert.That(vm.Harness).IsEqualTo(Assignments.Harness);

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"secret {Secret}", "router cogito-europe-west6", $"vm {Name} in europe-west6-a"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.SecretLabels[Secret][GcpProvider.HarnessLabel]).IsEqualTo(Assignments.Harness);

        var install = this.ssh.Sessions.Single(session => FakeSsh.ArgumentsOf(session.Command)?[0] == "install");
        await Assert.That(install.Command).Contains("--key -");
        await Assert.That(install.Command).Contains("--store-key-sealed");
        await Assert.That(install.Input).IsEqualTo(FakeWork.Key);
        await Assert.That(this.ssh.ConnectionKeys[Name]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.ssh.StoreKeys[Name]).IsEqualTo(this.cloud.Secrets[Secret]);
        await Assert.That(this.ssh.Sessions.Any(session => session.Command.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal) || line.Contains(this.cloud.Secrets[Secret], StringComparison.Ordinal))).IsFalse();

        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning && report.Reference == $"{Name} (europe-west6-a, e2-standard-2, TPM)")).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.ssh.Sessions.All(session => session.User == FakeGcpCloud.User)).IsTrue();
    }

    [Test]
    public async Task ADeployOfAnArmSizeMakesItInTheZoneThatOffersIt()
    {
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm")), CancellationToken.None));

        var (request, zone) = this.cloud.Created.Single();
        await Assert.That(zone).IsEqualTo("europe-west6-b");
        await Assert.That(request.Architecture).IsEqualTo("arm64");
        await Assert.That(request.UserData).Contains(Assignments.Address("1.2.0", "linux-arm64"));
    }

    [Test]
    public async Task ADeployUnderThePlatformsCustodyMakesNoKey()
    {
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets).IsEmpty();
        var install = this.ssh.Sessions.Single(session => FakeSsh.ArgumentsOf(session.Command)?[0] == "install");
        await Assert.That(install.Command).DoesNotContain("--store-key-sealed");
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).DoesNotContain("install-key");
    }

    [Test]
    public async Task AKeptKeyIsNeverOverwritten()
    {
        this.cloud.Secrets[Secret] = "the-kept-key";

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[Secret]).IsEqualTo("the-kept-key");
        await Assert.That(this.ssh.StoreKeys[Name]).IsEqualTo("the-kept-key");
    }

    // Scenario: A zone out of capacity is passed over within the region
    [Test]
    public async Task AZoneOutOfCapacityIsPassedOverWithinTheRegion()
    {
        this.cloud.OutOfCapacity.Add("europe-west6-a");

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Created.Single().Zone).IsEqualTo("europe-west6-b");
        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-a", "europe-west6-b"], CollectionOrdering.Matching);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Information: europe-west6-a has no capacity for e2-standard-2", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: A region out of capacity is never left
    [Test]
    public async Task ARegionOutOfCapacityIsNeverLeft()
    {
        this.cloud.OutOfCapacity.UnionWith(["europe-west6-a", "europe-west6-b", "europe-west6-c"]);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("europe-west6-a: The zone");
        await Assert.That(failed.Message).Contains("europe-west6-b: The zone");
        await Assert.That(failed.Message).Contains("europe-west6-c: The zone");
        await Assert.That(failed.Message).Contains("no other region is tried");
        await Assert.That(this.cloud.CreationsTried.All(zone => zone.StartsWith("europe-west6-", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.cloud.Vms).IsEmpty();
    }

    // Scenario: A quota refusal is not tried in another zone
    [Test]
    public async Task AQuotaRefusalIsNotTriedInAnotherZone()
    {
        this.cloud.Refusing["europe-west6-a"] = "QUOTA_EXCEEDED: Quota 'CPUS' exceeded. Limit: 8.0 in region europe-west6.";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("QUOTA_EXCEEDED: Quota 'CPUS' exceeded");
        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-a"]);
    }

    [Test]
    public async Task AZoneThatIsNotUpIsNotTried()
    {
        this.cloud.Zones["europe-west6"][0] = new GcpZone("europe-west6-a", false);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-b"]);
    }

    [Test]
    public async Task ADeployOfASizeNoZoneOffersFailsNamingItsTypeAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("europe-west6's size gone is n1-retired, which no zone of europe-west6 offers: nothing was made.");
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario: A VM of the harness's name it didn't make is refused
    [Test]
    public async Task AVmOfTheHarnesssNameItDidntMakeIsRefused()
    {
        this.cloud.Add(Assignments.Harness, label: null);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in europe-west6 is not this harness's VM: nothing was done.");
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    // Scenario: A host key that isn't the one published is refused
    [Test]
    public async Task AHostKeyThatIsntTheOnePublishedIsRefused()
    {
        this.cloud.Add(Assignments.Harness);
        this.ssh.Gateways[Name] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Impostors.Add(Name);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.3.0")), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name}'s host key is not the one Compute Engine publishes: nothing was sent.");
        await Assert.That(this.ssh.Sessions).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name} (10.172.0.9) presented a host key other than", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AVmThatPublishesNoHostKeyIsWaitedForThenFails()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.HostKeys[Name] = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} could not be logged in to within 10 minutes.");
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    // Scenario: A VM whose bootstrap failed with nothing installed is made again next time
    [Test]
    public async Task AVmWhoseBootstrapFailedWithNothingInstalledIsDeleted()
    {
        this.ssh.Bootstrap = 1;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name}'s bootstrap failed (status: error), so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Events[^1]).IsEqualTo($"delete {Name}");
    }

    [Test]
    public async Task ABootstrapThatFailedWhereSomethingIsInstalledGoesOn()
    {
        this.cloud.Add(Assignments.Harness);
        this.ssh.Gateways[Name] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Bootstrap = 1;

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Vms.ContainsKey(Name)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name}'s bootstrap failed (status: error), but it holds", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AVmJustMadeThatCantBeLoggedInToIsDeleted()
    {
        this.ssh.Unreachable.Add(Name);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} could not be logged in to within 10 minutes of its making, so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
    }

    // Scenario: Stopping a harness stops its VM
    [Test]
    public async Task StoppingAHarnessStopsItsVmAfterSetupsStop()
    {
        this.cloud.Add(Assignments.Harness);
        this.ssh.Gateways[Name] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Pumped(this.Provider().StopAsync(new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped")), CancellationToken.None));

        await Assert.That(this.ssh.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Events).IsEquivalentTo([$"stop {Name}"]);
        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Stopped);
    }

    [Test]
    public async Task StoppingAStoppedVmIsDone()
    {
        this.cloud.Add(Assignments.Harness, state: VmState.Stopped);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Stopped, $"{Name} is stopped.", $"{Name} (europe-west6-a, e2-standard-2, TPM)"));
    }

    [Test]
    public async Task StartingAStoppedVmStartsItBeforeSetup()
    {
        this.cloud.Add(Assignments.Harness, state: VmState.Stopped);
        this.ssh.Gateways[Name] = new GatewayStatus("1.2.0", "cogito2", true, false);

        await this.Pumped(this.Provider().StartAsync(new FakeWork(Assignments.Of(WorkAssignment.Start)), CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"start {Name}"]);
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "start", "status"], CollectionOrdering.Matching);
    }

    // Scenario: Starting a stopped VM in a zone out of capacity
    [Test]
    public async Task StartingAStoppedVmInAZoneOutOfCapacityFailsAndMakesNothingElsewhere()
    {
        this.cloud.Add(Assignments.Harness, state: VmState.Stopped);
        this.cloud.StartRefused.Add("europe-west6-a");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StartAsync(new FakeWork(Assignments.Of(WorkAssignment.Start)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("ZONE_RESOURCE_POOL_EXHAUSTED");
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Vms[Name].Zone).IsEqualTo("europe-west6-a");
    }

    [Test]
    public async Task ADeployOfAStoppedHarnessLeavesItsVmStopped()
    {
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, run: "stopped")), CancellationToken.None));

        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Stopped);
        await Assert.That(this.cloud.Events[^1]).IsEqualTo($"stop {Name}");
    }

    [Test]
    public async Task AnActionOtherThanDeployWithNoVmFailsSayingThereIsNone()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no VM for harness {Assignments.Harness}: deploy it first.");
    }

    // Scenario: Removing a harness deletes its VM and leaves the network
    [Test]
    public async Task RemovingAHarnessDeletesItsVmAndKeyAndLeavesTheNetwork()
    {
        this.cloud.Routers.Add("cogito-europe-west6");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Secrets[Secret] = "a key";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: true));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"delete {Name}", $"delete secret {Secret}"], CollectionOrdering.Matching);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Name} is deleted, with its disk, and its store key, {Secret}, is deleted.");
        await Assert.That(this.cloud.Routers).Contains("cogito-europe-west6");
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task RemovingAHarnessWhoseKeyIsKeptKeepsIt()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.Secrets[Secret] = "a key";

        await this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepKey: true)), CancellationToken.None);

        await Assert.That(this.cloud.Secrets.ContainsKey(Secret)).IsTrue();
    }

    // Scenario: Removing a harness that has nothing
    [Test]
    public async Task RemovingAHarnessThatHasNothingIsGone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Gone, $"There is no VM for harness {Assignments.Harness}.", null));
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario: A region's first deploy makes its router and NAT
    [Test]
    public async Task ARegionsFirstDeployMakesItsRouterAndNatThenTheVm()
    {
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: Guid.NewGuid().ToString("N"))), CancellationToken.None));

        await Assert.That(this.cloud.Events.Count(@event => @event.StartsWith("router", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(this.cloud.Events[0]).IsEqualTo("router cogito-europe-west6");
        await Assert.That(this.logger.Lines).Contains("Information: Made the router and NAT cogito-europe-west6 for europe-west6's VMs.");
    }

    // Scenario: A project without the template's VPC
    [Test]
    public async Task AProjectWithoutTheTemplatesVpcFailsSayingTheTemplateMakesIt()
    {
        this.cloud.NetworkExists = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("deploy/gcp's template makes the VPC cogito");
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    [Test]
    public async Task ADeployOfAHarnessThereAtItsVersionDoesNothingToIt()
    {
        this.cloud.Add(Assignments.Harness);
        this.ssh.Gateways[Name] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).DoesNotContain("install");
    }

    // Scenario: Rebooting a machine
    [Test]
    public async Task RebootingAMachineRunsSystemctlRebootAndWaitsForALoginInANewBoot()
    {
        this.cloud.Add(Assignments.Harness);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot));

        await this.Pumped(this.Provider().RebootAsync(work, CancellationToken.None));

        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Rebooting);
        var commands = this.ssh.Sessions.Select(session => session.Command).ToList();
        await Assert.That(commands).IsEquivalentTo([GcpProvider.BootScript, GcpProvider.BootScript, GcpProvider.RebootScript, GcpProvider.BootScript], CollectionOrdering.Matching);
        await Assert.That(this.ssh.Boots[Name]).IsEqualTo(1);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AStoppedHarnesssMachineIsNotRead()
    {
        this.cloud.Add(Assignments.Harness, state: VmState.Stopped);

        var status = await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None);

        await Assert.That(status).IsNull();
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task ARunningHarnesssMachineIsReadWithMachineStatus()
    {
        this.cloud.Add(Assignments.Harness);

        var status = await this.Provider().StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None);

        await Assert.That(status).IsEqualTo(this.ssh.Machine);
    }

    [Test]
    public async Task ItsMachinesAreItsLabelledVmsInTheCataloguesRegions()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(other, zone: "europe-west2-a");
        this.cloud.Add(Guid.NewGuid().ToString("N"), label: null);

        var machines = await this.Provider().MachinesAsync(CancellationToken.None);

        await Assert.That(machines).IsEquivalentTo([Machine.OfHarness(Assignments.Harness)]);
    }

    // Scenario: The location is the project's and the region's
    [Test]
    public async Task TheLocationIsTheProjectsNumberAndTheRegion()
    {
        var location = await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(location).IsEqualTo(Locations.OfScope("gcp", FakeGcpCloud.Number, "europe-west6"));
    }

    [Test]
    public async Task TheTypesAreTheRegionsReadOnceADay()
    {
        var provider = this.Provider();

        var types = await provider.TypesAsync(Catalogue.Environments[0], CancellationToken.None);
        _ = await provider.TypesAsync(Catalogue.Environments[0], CancellationToken.None);
        this.time.Advance(TimeSpan.FromDays(1));
        _ = await provider.TypesAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(types.Select(type => type.Type)).IsEquivalentTo(["e2-standard-2", "t2a-standard-2"]);
        await Assert.That(this.cloud.TypeReads).IsEqualTo(2);
    }

    private async Task Pumped(Task acting)
    {
        while (!acting.IsCompleted)
        {
            this.time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }

        await acting;
    }

    private GcpProvider Provider() =>
        new(
            this.cloud,
            new ProviderContext(new ConfigurationBuilder().Build(), Path.GetTempPath(), this.logger, Catalogue),
            Options,
            new GcpSizes(this.cloud, this.time),
            new GcpZones(this.cloud, this.logger),
            new GcpSsh(this.cloud, this.ssh, this.keys, this.logger),
            new SecretManagerHarnessKeys(this.cloud, Options),
            this.logger,
            this.time);
}
