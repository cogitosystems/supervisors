using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Azure.Tests;

/// <summary>
/// The azure provider (feature 0009; feature 0061 R5, R6, R8, R9) against a fake Azure whose VMs run a fake Setup: a VM
/// per machine, machine-&lt;id&gt;, found by name and acted on only when tagged cogito-machine=&lt;id&gt;; made at a provision
/// with its network, bootstrapped with the provision's bundle and waited for; started, deallocated and deleted by machine
/// work alone. Harness actions act on one gateway on the machine's running VM, and fail on none or a stopped one, but
/// remove, which forgets the key. Machine work and harness work on one machine, and its reads, run one at a time.
/// </summary>
public sealed partial class AzureProviderTests
{
    private static readonly AzureOptions Options = new(Guid.Parse("00000000-0000-0000-0000-000000000001"), "harnesses");

    internal static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment(
            "westeurope",
            null,
            null,
            [
                new ConfiguredSize("small", null, null, "Standard_B2s", false),
                new ConfiguredSize("large", null, null, "Standard_D4s_v5", true),
                new ConfiguredSize("arm", null, null, "Standard_D2ps_v5", false),
                new ConfiguredSize("gone", null, null, "Standard_Retired", false),
            ]),
    ]);

    // A removed harness whose archive a restore reads the key of (feature 0036).
    private const string Archived = "5e0b9a7c3d2f41e8b6a4c2d0e8f6a4b2";

    private readonly FakeAzureCloud cloud = new();
    private readonly FakeVms vms = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new();
    private readonly FakeHarnessKeys keys;

    public AzureProviderTests()
    {
        this.keys = new FakeHarnessKeys(this.cloud);
        this.cloud.Runner = this.vms.Run;
        this.cloud.Sizes["westeurope"] =
        [
            new ProviderType("Standard_B2s", new SizeSpecification(2, 4096, 64, null, "x64", "linux")),
            new ProviderType("Standard_D4s_v5", new SizeSpecification(4, 16384, 64, null, "x64", "linux")),
            new ProviderType("Standard_D2ps_v5", new SizeSpecification(2, 8192, 64, null, "arm64", "linux")),
        ];
    }

    private static string Vm => Assignments.Vm;

    private static string Secret => $"harness-{Assignments.Harness}";

    // Phase 1 scenario: provision M, deploy A and B on it, stop A, stop and start M, remove both, deprovision M
    [Test]
    public async Task OneVmServesTheMachineThroughoutItsLife()
    {
        var provider = this.Provider();
        var a = Assignments.Harness;
        var b = Assignments.Other;

        var provision = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));
        await provider.ProvisionAsync(provision, CancellationToken.None);
        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: a, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);
        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: b, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Vm]);
        await Assert.That(this.cloud.Created.Count).IsEqualTo(1);
        await Assert.That(this.vms.Gateway(Vm, a).Active).IsTrue();
        await Assert.That(this.vms.Gateway(Vm, b).Active).IsTrue();
        await Assert.That(this.vms.Targets.Where(target => target.Harness == a).Select(target => target.Target)).IsEquivalentTo(
            ["status", "install-key", "install", "status"], CollectionOrdering.Matching);

        await provider.StopAsync(new FakeWork(Assignments.Of(WorkAssignment.Stop, harness: a, run: "stopped")), CancellationToken.None);
        await provider.StopAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop)), CancellationToken.None);
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Deallocated);
        await provider.StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None);
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
        await Assert.That(this.vms.Gateway(Vm, a).Active).IsFalse();
        await Assert.That(this.vms.Gateway(Vm, b).Active).IsTrue();

        await provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, harness: a, keepData: false)), CancellationToken.None);
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Vm]);
        await provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, harness: b, keepData: false)), CancellationToken.None);
        await Assert.That(this.vms.Gateways).IsEmpty();
        await Assert.That(this.cloud.Vms.Keys).IsEquivalentTo([Vm]);
        await provider.DeprovisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision)), CancellationToken.None);

        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAzureCloud.DeallocateAsync))).IsEqualTo(1);
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAzureCloud.StartAsync))).IsEqualTo(1);
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAzureCloud.DeleteAsync))).IsEqualTo(1);
        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted).IsEquivalentTo([a, b]);

        // every line about what was done to the VM names the machine
        string[] verbs = ["Made", "Deallocated", "Started", "Deleted"];
        var about = this.logger.Lines.Where(line => verbs.Any(verb => line.StartsWith($"Information: {verb} {Vm}", StringComparison.Ordinal))).ToList();
        await Assert.That(about.Count).IsEqualTo(4);
        await Assert.That(about.All(line => line.Contains($"for machine {Assignments.Machine}", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: A provision makes machine-<M>, tagged as M's, of the size's type, bootstrapped with the x64 bundle
    [Test]
    public async Task AProvisionMakesTheMachinesVmBootstrappedWithItsBundle()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "small"));

        await this.Provider().ProvisionAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.NetworksMade).IsEquivalentTo(["westeurope"]);
        var made = this.cloud.Created.Single();
        await Assert.That(made.Name).IsEqualTo(Vm);
        await Assert.That(made.Machine).IsEqualTo(Assignments.Machine);
        await Assert.That(made.Region).IsEqualTo("westeurope");
        await Assert.That(made.Size).IsEqualTo("Standard_B2s");
        await Assert.That(made.Architecture).IsEqualTo("x64");
        await Assert.That(made.TrustedLaunch).IsTrue();
        await Assert.That(made.UserData).Contains(Assignments.Address("1.2.0", "linux-x64"));
        await Assert.That(made.UserData).Contains(Assignments.Sha256("1.2.0", "linux-x64"));
        await Assert.That(this.cloud.Vms[Vm].MachineTag).IsEqualTo(Assignments.Machine);

        // its agent, then the bootstrap; no Setup and no harness
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAzureCloud.CreateAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAzureCloud.AgentReadyAsync)));
        await Assert.That(this.Scripts()).IsEquivalentTo(["bootstrap"]);
        await Assert.That(work.Reports.Select(report => report.Phase).Distinct()).IsEquivalentTo([MachinePhases.Provisioning]);
        // feature 0073 R1, R2: each wait reported as it begins, with its limit
        await Assert.That(work.Reports.Select(report => report.Message).ToList()).IsEquivalentTo(
            [
                (string?)$"Making {Vm}, Standard_B2s in westeurope, with a vTPM.",
                $"{Vm} is made; waiting up to 10 minutes for its agent.",
                $"{Vm}'s agent is ready; waiting up to 15 minutes for its bootstrap.",
                $"{Vm} is made and bootstrapped: Standard_B2s in westeurope.",
            ],
            CollectionOrdering.Matching);
        await Assert.That(this.logger.Lines).Contains($"Information: Made {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope, with a vTPM.");
    }

    [Test]
    public async Task AProvisionOfNoSizeMakesTheEnvironmentsDefault()
    {
        await this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: null)), CancellationToken.None);

        await Assert.That(this.cloud.Created.Single().Size).IsEqualTo("Standard_D4s_v5");
    }

    [Test]
    public async Task AnArmSizeIsMadeArm64WithItsBundle()
    {
        await this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "arm")), CancellationToken.None);

        var made = this.cloud.Created.Single();
        await Assert.That(made.Architecture).IsEqualTo("arm64");
        await Assert.That(made.UserData).Contains(Assignments.Address("1.2.0", "linux-arm64"));
        await Assert.That(made.UserData).DoesNotContain(Assignments.Address("1.2.0", "linux-x64"));
    }

    [Test]
    public async Task AProvisionWithNoBundleForTheSizeFailsBeforeAnythingIsMade()
    {
        var assignment = FakeMachineWork.Of(MachineAssignment.Provision, size: "arm") with
        {
            Bundles = [new WorkBundle("linux-x64", Assignments.Address("1.2.0", "linux-x64"), Assignments.Sha256("1.2.0", "linux-x64"))],
        };

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().ProvisionAsync(new FakeMachineWork(assignment), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("no bundle for linux-arm64");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    // ADR-0077: a provision with no version fails before anything is made
    [Test]
    public async Task AProvisionWithNoVersionFailsBeforeAnythingIsMade()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, version: null)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("No version is current");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAzureCloud.FindAsync)]);
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task AProvisionWhoseSizeIsNotInTheCatalogueFailsAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "huge")), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo("westeurope offers no size \"huge\": nothing was made.");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task AProvisionOfASizeAzureNoLongerOffersFailsNamingItsType()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("Standard_Retired, which Azure doesn't offer");
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    [Test]
    public async Task AProvisionInNoEnvironmentTheSupervisorDeclaresFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision), environment: "northeurope"), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"Machine {Assignments.Machine} is in no environment this supervisor declares: nothing was made.");
        await Assert.That(this.cloud.Created).IsEmpty();
    }

    // Scenario: A provision of machine M whose server is already there and bootstrapped makes nothing, and ends done
    [Test]
    public async Task AProvisionRepeatedFindsTheVmAndMakesNothing()
    {
        this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Provider().ProvisionAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.StartAsync));
        await Assert.That(this.Scripts()).IsEquivalentTo(["bootstrap"]);
        await Assert.That(work.Reports.Select(report => report.Message)).IsEquivalentTo(
            [
                (string?)$"{Vm} is there already; waiting up to 10 minutes for its agent, then checking its bootstrap.",
                $"{Vm}'s agent is ready; waiting up to 15 minutes for its bootstrap.",
                $"{Vm} is made and bootstrapped: Standard_B2s in westeurope.",
            ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AProvisionOfAMachineWhoseVmIsDeallocatedStartsIt()
    {
        this.cloud.Add(Assignments.Machine, VmPower.Deallocated);

        await this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None);

        await Assert.That(this.cloud.Created).IsEmpty();
        await Assert.That(this.cloud.Vms[Vm].Power).IsEqualTo(VmPower.Running);
    }

    // Scenario: A bootstrap that failed on a VM this provision made deletes it
    [Test]
    public async Task ABootstrapThatFailedOnAVmTheProvisionMadeDeletesIt()
    {
        this.vms.Bootstrap = "failed: 1";
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().ProvisionAsync(work, CancellationToken.None));

        // feature 0073 R2: the last report before the failure names the wait it failed in
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Vm}'s agent is ready; waiting up to 15 minutes for its bootstrap.");

        await Assert.That(failed!.Message).IsEqualTo($"{Vm}'s bootstrap failed (failed: 1), so it was deleted: the next attempt makes it again.");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Vm}'s bootstrap failed", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.logger.Lines).Contains($"Information: Deleted {Vm} for machine {Assignments.Machine}: Standard_B2s in westeurope.");
    }

    // R6: a VM found there already may hold harnesses: a bootstrap that failed on it keeps it
    [Test]
    public async Task ABootstrapThatFailedOnAVmFoundThereAlreadyKeepsIt()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.vms.Bootstrap = "failed: 1";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"{Vm}'s bootstrap failed (failed: 1); it was there already, and is kept: the platform deprovisions the machine and provisions it again.");
        await Assert.That(this.cloud.Vms.ContainsKey(Vm)).IsTrue();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeleteAsync));
        await Assert.That(this.vms.Gateways.ContainsKey((Vm, Assignments.Harness))).IsTrue();
    }

    // Scenario: Azure refuses the size for capacity or quota
    [Test]
    public async Task AzureRefusingTheSizeFailsTheProvisionWithItsMessageLeavingOnlyTheNetwork()
    {
        this.cloud.CreateFailure = new WorkFailedException("Azure refused: SkuNotAvailable: The requested VM size Standard_B2s is currently not available in location 'westeurope'.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("SkuNotAvailable");
        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["westeurope"]);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeleteAsync));
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // Non-functional: a provision whose VM Azure began and failed deletes what was begun
    [Test]
    public async Task AVmAzureBeganAndFailedIsDeleted()
    {
        this.cloud.CreateFailure = new WorkFailedException("Azure refused: AllocationFailed.");
        this.cloud.CreateBegun = true;

        await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(this.cloud.Vms).IsEmpty();
        await Assert.That(this.cloud.Calls).Contains(nameof(IAzureCloud.DeleteAsync));
    }

    // Scenario: An azure size without Trusted Launch is a weak host (feature 0010 R23)
    [Test]
    public async Task ASizeWithoutTrustedLaunchIsMadeWithoutAndIsAWeakHost()
    {
        this.cloud.NoTrustedLaunch.Add("Standard_B2s");
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Provider().ProvisionAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Created.Single().TrustedLaunch).IsFalse();
        await Assert.That(work.Reports[0].Message).IsEqualTo($"Making {Vm}, Standard_B2s in westeurope, with no TPM.");
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning: ", StringComparison.Ordinal) && line.Contains("weak host", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AnAgentNeverReadyOnANewVmFailsTheProvisionAfterTenMinutes()
    {
        this.cloud.AgentReady = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("did not report ready within 10 minutes");
        await Assert.That(this.cloud.Runs).IsEmpty();
    }

    // #44: before a failed bootstrap's VM is deleted, the end of the bootstrap's log is read; the log keeps all of it with
    // its status, and the failure ends with its last lines
    [Test]
    public async Task ABootstrapThatFailedReadsTheBootstrapLogBeforeDeleting()
    {
        this.vms.Bootstrap = "failed: 1";
        this.vms.BootstrapLog = "Fetching the bundle.\nbootstrap: the bundle's SHA-256 is not the one asked for.\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo(
            $"{Vm}'s bootstrap failed (failed: 1), so it was deleted: the next attempt makes it again. It ended: Fetching the bundle. | bootstrap: the bundle's SHA-256 is not the one asked for.");
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAzureCloud.DeleteAsync))).IsGreaterThan(this.cloud.Calls.LastIndexOf(nameof(IAzureCloud.RunAsync)));
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith($"Warning: {Vm}'s bootstrap did not succeed. Its status said:\nfailed: 1\nThe end of /var/log/cogito/bootstrap.log:\n", StringComparison.Ordinal)
            && line.EndsWith("bootstrap: the bundle's SHA-256 is not the one asked for.", StringComparison.Ordinal))).IsTrue();
    }

    // #44: an agent never ready: the end of its serial log is read, logged and ends the failure
    [Test]
    public async Task AnAgentNeverReadyReadsTheSerialLog()
    {
        this.cloud.AgentReady = false;
        this.cloud.SerialLog = "[  OK  ] Started cloud-final.service.\r\nwalinuxagent: Provisioning failed.\r\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith("within 10 minutes. It ended: [  OK  ] Started cloud-final.service. | walinuxagent: Provisioning failed.");
        await Assert.That(this.logger.Lines.Any(line => line.Contains("The end of its serial log:\n[  OK  ] Started cloud-final.service.", StringComparison.Ordinal))).IsTrue();
    }

    // #44: a serial log Azure won't give (a VM made before boot diagnostics) is logged, and the failure is as before
    [Test]
    public async Task ASerialLogThatCannotBeReadLeavesTheFailureAsItIs()
    {
        this.cloud.AgentReady = false;
        this.cloud.SerialLogFailure = new WorkFailedException("Azure refused to read machine's serial log: BootDiagnosticsNotEnabled: Boot diagnostics is not enabled.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith("did not report ready within 10 minutes.");
        await Assert.That(this.logger.Lines.Any(line => line.Contains("serial log could not be read: Azure refused", StringComparison.Ordinal))).IsTrue();
    }
}
