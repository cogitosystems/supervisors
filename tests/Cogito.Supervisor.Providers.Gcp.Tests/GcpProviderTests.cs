using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>
/// The gcp provider's actions (R4 to R16; feature 0061 R5, R6, R12) against a fake Google Cloud whose VMs run a fake Setup
/// over a fake SSH: a VM per machine, machine-&lt;id&gt;, found by its label and refused when labelled otherwise, made at
/// the machine's provision in its region's first zone with capacity and never outside the region (ADR-0072), behind the
/// region's NAT, waited for until it can be logged in to and its bootstrap is done, stopped, started and deleted as the
/// platform's machine work says; harness work acting on its gateway on that VM alone, never making, starting, stopping or
/// deleting it; the connection key on SSH's standard input and a held store key sealed to the install key Setup makes
/// (R14, ADR-0056).
/// </summary>
public sealed partial class GcpProviderTests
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

    private static string Machine => Assignments.Machine;

    private static string Secret => $"harness-{Assignments.Harness}";

    private static string Gateway => FakeSsh.GatewayOf(Name, Assignments.Harness);

    // Scenario (feature 0061, phase 2): one VM per machine, stopped and started once, then deleted
    [Test]
    public async Task AMachinesLifeIsOneVmThatItsHarnessesShare()
    {
        var other = Guid.NewGuid().ToString("N");
        var provider = this.Provider();

        await this.Pumped(provider.ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));
        await this.Pumped(provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));
        await this.Pumped(provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: other)), CancellationToken.None));
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Name]);
        await Assert.That(this.ssh.Gateways.Keys).IsEquivalentTo([Gateway, FakeSsh.GatewayOf(Name, other)]);

        await this.Pumped(provider.StopAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop)), CancellationToken.None));
        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Stopped);
        await this.Pumped(provider.StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None));
        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Running);

        await this.Pumped(provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: false)), CancellationToken.None));
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Name]);
        await this.Pumped(provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: false, harness: other)), CancellationToken.None));
        await Assert.That(this.ssh.Gateways).IsEmpty();
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Name]);

        var deprovision = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));
        await provider.DeprovisionAsync(deprovision, CancellationToken.None);

        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Created.Count).IsEqualTo(1);
        await Assert.That(this.cloud.Events).IsEquivalentTo(
            ["router cogito-europe-west6", $"vm {Name} in europe-west6-a", $"stop {Name}", $"start {Name}", $"delete {Name}"], CollectionOrdering.Matching);
        await Assert.That(deprovision.Reports.Single()).IsEqualTo((MachinePhases.Removing, $"Deleting {Name} in europe-west6-a, with its disk."));
        await Assert.That(this.logger.Lines).Contains($"Information: Made {Name} for machine {Machine}: e2-standard-2 in europe-west6-a, with a vTPM.");
        await Assert.That(this.logger.Lines).Contains($"Information: Stopped {Name} for machine {Machine}: e2-standard-2 in europe-west6-a.");
        await Assert.That(this.logger.Lines).Contains($"Information: Started {Name} for machine {Machine}: e2-standard-2 in europe-west6-a.");
        await Assert.That(this.logger.Lines).Contains($"Information: Deleted {Name} for machine {Machine}: e2-standard-2 in europe-west6-a.");
    }

    // Scenario: A provision makes a private VM for the machine
    [Test]
    public async Task AProvisionMakesAPrivateVmLabelledAsTheMachines()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        var (request, zone) = this.cloud.Created.Single();
        await Assert.That(zone).IsEqualTo("europe-west6-a");
        await Assert.That(request.Machine).IsEqualTo(Machine);
        await Assert.That(request.Type).IsEqualTo("e2-standard-2");
        await Assert.That(request.Region).IsEqualTo("europe-west6");
        await Assert.That(request.Startup).Contains(Assignments.Address("1.2.0", "linux-x64"));
        var vm = this.cloud.Vms[Name];
        await Assert.That(vm.Machine).IsEqualTo(Machine);
        await Assert.That(this.cloud.Events).IsEquivalentTo(["router cogito-europe-west6", $"vm {Name} in europe-west6-a"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Secrets).IsEmpty();
        await Assert.That(this.ssh.Sessions.Select(session => session.Command)).Contains(MachineBootstrap.ReadyScript);
        await Assert.That(work.Reports.All(report => report.Phase == MachinePhases.Provisioning)).IsTrue();
        // feature 0073 R1, R2: each wait reported as it begins, with its limit
        await Assert.That(work.Reports.Select(report => report.Message).ToList()).IsEquivalentTo(
            [
                (string?)$"Making {Name}, e2-standard-2 in europe-west6.",
                $"{Name} is made in europe-west6-a; waiting up to 10 minutes for its login.",
                $"{Name} can be logged in to; waiting up to 15 minutes for its bootstrap.",
                $"{Name} is made and bootstrapped: e2-standard-2 in europe-west6-a, with a vTPM.",
            ],
            CollectionOrdering.Matching);
        await Assert.That(this.ssh.Sessions.All(session => session.User == FakeGcpCloud.User)).IsTrue();
    }

    [Test]
    public async Task AProvisionOfAnArmSizeMakesItInTheZoneThatOffersIt()
    {
        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "arm")), CancellationToken.None));

        var (request, zone) = this.cloud.Created.Single();
        await Assert.That(zone).IsEqualTo("europe-west6-b");
        await Assert.That(request.Architecture).IsEqualTo("arm64");
        await Assert.That(request.Startup).Contains(Assignments.Address("1.2.0", "linux-arm64"));
    }

    // Scenario (feature 0061, phase 2): a provision whose first zone has no capacity is made in the region's next zone
    [Test]
    public async Task AProvisionWhoseFirstZoneHasNoCapacityIsMadeInTheRegionsNextZone()
    {
        this.cloud.OutOfCapacity.Add("europe-west6-a");
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        // feature 0073 R4: the zone tried next, reported before the VM is made there
        var messages = work.Reports.Select(report => report.Message).ToList();
        await Assert.That(messages[1]).IsEqualTo("europe-west6-a has no capacity for e2-standard-2; trying europe-west6-b.");
        await Assert.That(messages[2]).IsEqualTo($"{Name} is made in europe-west6-b; waiting up to 10 minutes for its login.");

        await Assert.That(this.cloud.Created.Single().Zone).IsEqualTo("europe-west6-b");
        await Assert.That(this.cloud.Vms[Name].Zone).IsEqualTo("europe-west6-b");
        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-a", "europe-west6-b"], CollectionOrdering.Matching);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Information: europe-west6-a has no capacity for e2-standard-2", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: A region out of capacity is never left
    [Test]
    public async Task ARegionOutOfCapacityIsNeverLeft()
    {
        this.cloud.OutOfCapacity.UnionWith(["europe-west6-a", "europe-west6-b", "europe-west6-c"]);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None)));

        // feature 0073 R4: each zone but the last reports trying the next
        await Assert.That(work.Reports.Select(report => report.Message).Skip(1).ToList()).IsEquivalentTo(
            [
                (string?)"europe-west6-a has no capacity for e2-standard-2; trying europe-west6-b.",
                "europe-west6-b has no capacity for e2-standard-2; trying europe-west6-c.",
            ],
            CollectionOrdering.Matching);

        await Assert.That(failed!.Message).Contains("europe-west6-a: The zone");
        await Assert.That(failed.Message).Contains("europe-west6-b: The zone");
        await Assert.That(failed.Message).Contains("europe-west6-c: The zone");
        await Assert.That(failed.Message).Contains("no other region is tried");
        await Assert.That(this.cloud.CreationsTried.All(zone => zone.StartsWith("europe-west6-", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.cloud.Finds.All(region => region == "europe-west6")).IsTrue();
        await Assert.That(this.cloud.Vms).IsEmpty();
    }

    // Scenario: A quota refusal is not tried in another zone
    [Test]
    public async Task AQuotaRefusalIsNotTriedInAnotherZone()
    {
        this.cloud.Refusing["europe-west6-a"] = "QUOTA_EXCEEDED: Quota 'CPUS' exceeded. Limit: 8.0 in region europe-west6.";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("QUOTA_EXCEEDED: Quota 'CPUS' exceeded");
        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-a"]);
    }

    [Test]
    public async Task AZoneThatIsNotUpIsNotTried()
    {
        this.cloud.Zones["europe-west6"][0] = new GcpZone("europe-west6-a", false);

        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(this.cloud.CreationsTried).IsEquivalentTo(["europe-west6-b"]);
    }

    [Test]
    public async Task AProvisionOfASizeNoZoneOffersFailsNamingItsTypeAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("europe-west6's size gone is n1-retired, which no zone of europe-west6 offers: nothing was made.");
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario (feature 0061): a provision with no version
    [Test]
    public async Task AProvisionWithNoVersionFailsAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, version: null)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("No version is current: the platform's owner makes one current, and the machine is provisioned with it.");
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.cloud.CreationsTried).IsEmpty();
    }

    // Scenario (feature 0061): a provision carried out again
    [Test]
    public async Task AProvisionOfAMachineWhoseVmIsThereAndBootstrappedMakesNothing()
    {
        this.cloud.Add(Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.cloud.CreationsTried).IsEmpty();
        await Assert.That(this.ssh.Sessions.Select(session => session.Command)).Contains(MachineBootstrap.ReadyScript);
        await Assert.That(work.Reports[0].Message).IsEqualTo($"{Name} is there already, in europe-west6-a; waiting up to 10 minutes for its login, then checking its bootstrap.");
    }

    [Test]
    public async Task AProvisionOfAMachineWhoseVmIsStoppedStartsIt()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);

        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"start {Name}"]);
    }

    // Scenario (feature 0061): a VM of the machine's name labelled as another machine's
    [Test]
    public async Task AVmLabelledAsAnotherMachinesIsRefusedNamingTheLabel()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Machine, label: other);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));
        var deploy = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in europe-west6-a is labelled cogito-machine={other}, not machine {Machine}'s: nothing was done.");
        await Assert.That(deploy!.Message).IsEqualTo(failed.Message);
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task AVmOfTheMachinesNameThatIsNotLabelledIsRefused()
    {
        this.cloud.Add(Machine, label: null);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().DeprovisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in europe-west6-a is labelled cogito-machine=(none), not machine {Machine}'s: nothing was done.");
        await Assert.That(this.cloud.Vms.ContainsKey(Name)).IsTrue();
    }

    // Scenario: A VM made now whose bootstrap failed is made again next time
    [Test]
    public async Task AVmMadeNowWhoseBootstrapFailedIsDeleted()
    {
        this.ssh.Bootstrap = "failed: 1";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name}'s bootstrap failed (failed: 1), so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Events[^1]).IsEqualTo($"delete {Name}");
    }

    [Test]
    public async Task AVmThereAlreadyWhoseBootstrapFailedIsKept()
    {
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Bootstrap = "failed: 1";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("it was there already, and is kept");
        await Assert.That(this.cloud.Vms.ContainsKey(Name)).IsTrue();
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    [Test]
    public async Task AVmJustMadeThatCantBeLoggedInToIsDeleted()
    {
        this.ssh.Unreachable.Add(Name);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} could not be logged in to within 10 minutes of its making, so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
    }

    // #44: before a failed bootstrap's VM is deleted, the end of the bootstrap's log is read; the log keeps all of it with
    // its status, and the failure ends with its last lines
    [Test]
    public async Task AVmMadeNowWhoseBootstrapFailedHasItsBootstrapLogReadFirst()
    {
        this.ssh.Bootstrap = "failed: 1: curl: (6) Could not resolve host: github.com";
        this.ssh.BootstrapLog = "Fetching the bundle.\ncurl: (6) Could not resolve host: github.com\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo(
            $"{Name}'s bootstrap failed (failed: 1: curl: (6) Could not resolve host: github.com), so it was deleted: the next attempt makes it again. It ended: Fetching the bundle. | curl: (6) Could not resolve host: github.com");
        await Assert.That(this.ssh.Sessions.Select(session => session.Command)).Contains(MachineBootstrap.LogScript);
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith($"Warning: {Name}'s bootstrap did not succeed. Its status said:\nfailed: 1: curl: (6) Could not resolve host: github.com\nThe end of /var/log/cogito/bootstrap.log:\n", StringComparison.Ordinal)
            && line.EndsWith("curl: (6) Could not resolve host: github.com", StringComparison.Ordinal))).IsTrue();
    }

    // #44: a VM that can't be logged in to has its serial port read before it is deleted
    [Test]
    public async Task AVmThatCantBeLoggedInToHasItsSerialPortReadBeforeItIsDeleted()
    {
        this.ssh.Unreachable.Add(Name);
        this.cloud.SerialPort = "google_guest_agent: Error creating user: useradd failed.\r\nsshd: fatal: no hostkeys available.\r\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith(
            "so it was deleted: the next attempt makes it again. It ended: google_guest_agent: Error creating user: useradd failed. | sshd: fatal: no hostkeys available.");
        await Assert.That(this.cloud.SerialPortsRead).IsEquivalentTo([Name]);
        await Assert.That(this.logger.Lines.Any(line => line.Contains("The end of its serial port's output:\ngoogle_guest_agent", StringComparison.Ordinal))).IsTrue();
    }

    // #44: a serial port Google Cloud won't give is logged, and the failure is as before
    [Test]
    public async Task ASerialPortThatCannotBeReadLeavesTheFailureAsItIs()
    {
        this.ssh.Unreachable.Add(Name);
        this.cloud.SerialPortFailure = new WorkFailedException("Google Cloud refused reading machine's serial port: PermissionDenied (denied).");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} could not be logged in to within 10 minutes of its making, so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.Contains("serial port could not be read: Google Cloud refused", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: A region's first provision makes its router and NAT
    [Test]
    public async Task ARegionsFirstProvisionMakesItsRouterAndNatThenTheVm()
    {
        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));
        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, machine: Guid.NewGuid().ToString("N"))), CancellationToken.None));

        await Assert.That(this.cloud.Vms.Count).IsEqualTo(2);
        await Assert.That(this.cloud.Events.Count(@event => @event.StartsWith("router", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(this.cloud.Events[0]).IsEqualTo("router cogito-europe-west6");
        await Assert.That(this.logger.Lines).Contains("Information: Made the router and NAT cogito-europe-west6 for europe-west6's VMs.");
    }

    // Scenario: A project without the template's VPC
    [Test]
    public async Task AProjectWithoutTheTemplatesVpcFailsSayingTheTemplateMakesIt()
    {
        this.cloud.NetworkExists = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("deploy/gcp's template makes the VPC cogito");
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario: A deploy installs the harness on its machine's VM
    [Test]
    public async Task ADeployInstallsTheHarnessOnItsMachinesVmAndMakesNoVm()
    {
        this.cloud.Add(Machine);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"secret {Secret}"]);
        await Assert.That(this.cloud.SecretLabels[Secret][GcpProvider.HarnessLabel]).IsEqualTo(Assignments.Harness);
        var install = this.ssh.Sessions.Single(session => FakeSsh.ArgumentsOf(session.Command)?[0] == "install");
        await Assert.That(install.Vm).IsEqualTo(Name);
        await Assert.That(install.Command).Contains("--key -");
        await Assert.That(install.Command).Contains("--store-key-sealed");
        await Assert.That(install.Input).IsEqualTo(FakeWork.Key);
        await Assert.That(this.ssh.ConnectionKeys[Gateway]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.ssh.StoreKeys[Gateway]).IsEqualTo(this.cloud.Secrets[Secret]);
        await Assert.That(this.ssh.Sessions.Any(session => session.Command.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal) || line.Contains(this.cloud.Secrets[Secret], StringComparison.Ordinal))).IsFalse();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.ssh.Sessions.All(session => session.User == FakeGcpCloud.User)).IsTrue();
    }

    // Scenario (feature 0061): two harnesses on one machine each have their own key, sealed to their own install
    [Test]
    public async Task TwoHarnessesOnOneMachineEachHaveTheirOwnKey()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Machine);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: other, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.ssh.StoreKeys[Gateway]).IsEqualTo(this.cloud.Secrets[Secret]);
        await Assert.That(this.ssh.StoreKeys[FakeSsh.GatewayOf(Name, other)]).IsEqualTo(this.cloud.Secrets[$"harness-{other}"]);
        await Assert.That(this.cloud.Secrets[Secret]).IsNotEqualTo(this.cloud.Secrets[$"harness-{other}"]);
        await Assert.That(this.ssh.Targets.Any(target => target.Target is "purge" or "uninstall")).IsFalse();
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task ADeployUnderThePlatformsCustodyMakesNoKey()
    {
        this.cloud.Add(Machine);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets).IsEmpty();
        var install = this.ssh.Sessions.Single(session => FakeSsh.ArgumentsOf(session.Command)?[0] == "install");
        await Assert.That(install.Command).DoesNotContain("--store-key-sealed");
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).DoesNotContain("install-key");
    }

    [Test]
    public async Task AKeptKeyIsNeverOverwritten()
    {
        this.cloud.Add(Machine);
        this.cloud.Secrets[Secret] = "the-kept-key";

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[Secret]).IsEqualTo("the-kept-key");
        await Assert.That(this.ssh.StoreKeys[Gateway]).IsEqualTo("the-kept-key");
    }

    [Test]
    public async Task ADeployOfAHarnessThereAtItsVersionDoesNothingToIt()
    {
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).DoesNotContain("install");
    }

    // Scenario (feature 0061): no server for the machine
    [Test]
    public async Task ADeployWithNoServerFailsAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Machine}: the platform provisions it first.");
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.cloud.CreationsTried).IsEmpty();
        await Assert.That(this.cloud.Secrets).IsEmpty();
    }

    [Test]
    public async Task AnUpdateWithNoServerFailsSayingThePlatformProvisionsItFirst()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Machine}: the platform provisions it first.");
    }

    // Scenario (feature 0061): a stopped machine's harness is started
    [Test]
    public async Task StartingAHarnessOnAStoppedVmFailsAndStartsNothing()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, false);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().StartAsync(new FakeWork(Assignments.Of(WorkAssignment.Start)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task StartingAHarnessStartsItsGatewayAlone()
    {
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, false);

        await this.Pumped(this.Provider().StartAsync(new FakeWork(Assignments.Of(WorkAssignment.Start)), CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.ssh.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "start", "status"], CollectionOrdering.Matching);
    }

    // Scenario: Stopping a harness stops its gateway, and its machine's VM runs on
    [Test]
    public async Task StoppingAHarnessStopsItsGatewayAndLeavesTheVmRunning()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Gateways[FakeSsh.GatewayOf(Name, other)] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Pumped(this.Provider().StopAsync(new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped")), CancellationToken.None));

        await Assert.That(this.ssh.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.ssh.Gateway(Name, Assignments.Harness).Active).IsFalse();
        await Assert.That(this.ssh.Gateway(Name, other).Active).IsTrue();
        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Running);
    }

    [Test]
    public async Task ADeployOfAStoppedHarnessLeavesItsGatewayStoppedAndTheVmRunning()
    {
        this.cloud.Add(Machine);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, run: "stopped")), CancellationToken.None));

        await Assert.That(this.ssh.Gateway(Name, Assignments.Harness).Active).IsFalse();
        await Assert.That(this.cloud.Vms[Name].State).IsEqualTo(VmState.Running);
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario (feature 0061): removing one of a machine's harnesses leaves its VM
    [Test]
    public async Task RemovingAHarnessPurgesItsGatewayDeletesItsKeyAndKeepsTheVm()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Gateways[FakeSsh.GatewayOf(Name, other)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.cloud.Secrets[Secret] = "a key";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: false));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.ssh.Targets.Select(target => target.Target)).Contains("purge");
        await Assert.That(this.ssh.Gateways.Keys).IsEquivalentTo([FakeSsh.GatewayOf(Name, other)]);
        await Assert.That(this.cloud.Events).IsEquivalentTo([$"delete secret {Secret}"]);
        await Assert.That(this.cloud.Vms.ContainsKey(Name)).IsTrue();
        await Assert.That(work.Reports[^1]).IsEqualTo((WorkPhases.Gone, $"Harness {Assignments.Harness}'s gateway is removed from {Name}, and its store key, {Secret}, is deleted.", null));
    }

    [Test]
    public async Task RemovingAHarnessWhoseKeyIsKeptKeepsIt()
    {
        this.cloud.Add(Machine);
        this.cloud.Secrets[Secret] = "a key";

        await this.Pumped(this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepKey: true)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets.ContainsKey(Secret)).IsTrue();
    }

    // Scenario (feature 0061): a machine deprovisioned first, then its harness removed
    [Test]
    public async Task RemovingAHarnessWithNoServerDeletesItsKeyAndIsGone()
    {
        this.cloud.Secrets[Secret] = "a key";
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Gone, $"There is no server for machine {Machine}, and its store key, {Secret}, is deleted.", null));
        await Assert.That(this.cloud.Events).IsEquivalentTo([$"delete secret {Secret}"]);
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task RemovingAHarnessThatHasNothingIsGone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Gone, $"There is no server for machine {Machine}.", null));
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    [Test]
    public async Task RemovingAHarnessFromAStoppedVmFails()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);
        this.cloud.Secrets[Secret] = "a key";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Secrets.ContainsKey(Secret)).IsTrue();
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    // Scenario: A host key that isn't the one published is refused
    [Test]
    public async Task AHostKeyThatIsntTheOnePublishedIsRefused()
    {
        this.cloud.Add(Machine);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.ssh.Impostors.Add(Name);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Pumped(this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update, version: "1.3.0")), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name}'s host key is not the one Compute Engine publishes: nothing was sent.");
        await Assert.That(this.ssh.Sessions).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name} (10.172.0.9) presented a host key other than", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AVmThatPublishesNoHostKeyIsWaitedForThenFails()
    {
        this.cloud.Add(Machine);
        this.cloud.HostKeys[Name] = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().UpdateAsync(new FakeWork(Assignments.Of(WorkAssignment.Update)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} could not be logged in to within 10 minutes.");
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    // Scenario (feature 0061): the platform stops a machine
    [Test]
    public async Task StoppingAMachineStopsItsVm()
    {
        this.cloud.Add(Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"stop {Name}"]);
        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Stopping, $"Stopping {Name} in europe-west6-a."));
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task StoppingAStoppedMachineIsDone()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Events).IsEmpty();
        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Stopping, $"{Name} is stopped already."));
    }

    [Test]
    public async Task StoppingAMachineWithNoServerFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().StopAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Machine}: the platform provisions it first.");
    }

    [Test]
    public async Task StartingAStoppedMachineStartsItsVmAndWaitsForALogin()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start));

        await this.Pumped(this.Provider().StartAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"start {Name}"]);
        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Starting, $"Starting {Name} in europe-west6-a; waiting up to 10 minutes for its login."));
        await Assert.That(this.ssh.Sessions.Select(session => session.Command)).IsEquivalentTo([GcpProvider.BootScript]);
    }

    // Scenario: Starting a stopped VM in a zone out of capacity
    [Test]
    public async Task StartingAMachineInAZoneOutOfCapacityFailsAndMakesNothingElsewhere()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);
        this.cloud.StartRefused.Add("europe-west6-a");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("ZONE_RESOURCE_POOL_EXHAUSTED");
        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Vms[Name].Zone).IsEqualTo("europe-west6-a");
    }

    [Test]
    public async Task DeprovisioningAMachineWithNoVmIsDone()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));

        await this.Provider().DeprovisionAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Removing, $"There is no {Name} in europe-west6: it is deleted already."));
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    [Test]
    public async Task DeprovisioningAMachineDeletesItsVmWhateverItHoldsAndLeavesTheNetwork()
    {
        this.cloud.Routers.Add("cogito-europe-west6");
        this.cloud.Add(Machine, state: VmState.Stopped);
        this.ssh.Gateways[Gateway] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Provider().DeprovisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision)), CancellationToken.None);

        await Assert.That(this.cloud.Events).IsEquivalentTo([$"delete {Name}"]);
        await Assert.That(this.cloud.Routers).Contains("cogito-europe-west6");
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task MaintainingAStoppedMachineFailsAndStartsNothing()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(
            () => this.Provider().MaintainAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Maintain)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Events).IsEmpty();
    }

    [Test]
    public async Task MaintainingAMachineRunsMachineConfigureOnItsVm()
    {
        this.cloud.Add(Machine);

        await this.Pumped(this.Provider().MaintainAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Maintain)), CancellationToken.None));

        await Assert.That(this.ssh.Targets).Contains((Name, "machine-configure"));
    }

    // Scenario: Rebooting a machine
    [Test]
    public async Task RebootingAMachineRunsSystemctlRebootAndWaitsForALoginInANewBoot()
    {
        this.cloud.Add(Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot));

        await this.Pumped(this.Provider().RebootAsync(work, CancellationToken.None));

        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Rebooting);
        var commands = this.ssh.Sessions.Select(session => session.Command).ToList();
        await Assert.That(commands).IsEquivalentTo([GcpProvider.BootScript, GcpProvider.BootScript, GcpProvider.RebootScript, GcpProvider.BootScript], CollectionOrdering.Matching);
        await Assert.That(this.ssh.Boots[Name]).IsEqualTo(1);
        await Assert.That(this.logger.Lines).Contains($"Information: Rebooted {Name} for machine {Machine}: e2-standard-2 in europe-west6-a.");
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AStoppedMachineIsNotRead()
    {
        this.cloud.Add(Machine, state: VmState.Stopped);

        var status = await this.Provider().StatusAsync(Providers.Machine.Of(Machine, Assignments.Location), CancellationToken.None);

        await Assert.That(status).IsNull();
        await Assert.That(this.ssh.Sessions).IsEmpty();
    }

    [Test]
    public async Task ARunningMachineIsReadWithMachineStatus()
    {
        this.cloud.Add(Machine);

        var status = await this.Provider().StatusAsync(Providers.Machine.Of(Machine, Assignments.Location), CancellationToken.None);

        await Assert.That(status).IsEqualTo(this.ssh.Machine);
    }

    [Test]
    public async Task AMachineHeldAtALocationNoEnvironmentIsIsNotRead()
    {
        this.cloud.Add(Machine);

        var status = await this.Provider().StatusAsync(Providers.Machine.Of(Machine, Locations.OfScope("gcp", FakeGcpCloud.Number, "europe-west2")), CancellationToken.None);

        await Assert.That(status).IsNull();
        await Assert.That(this.cloud.Finds).IsEmpty();
    }

    // Scenario: The location is the project's and the region's
    [Test]
    public async Task TheLocationIsTheProjectsNumberAndTheRegion()
    {
        var location = await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(location).IsEqualTo(Locations.OfScope("gcp", FakeGcpCloud.Number, "europe-west6"));
        await Assert.That(location).IsEqualTo(Assignments.Location);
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
