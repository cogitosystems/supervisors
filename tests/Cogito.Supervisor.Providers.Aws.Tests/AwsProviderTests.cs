using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>
/// The aws provider (R4 to R16, R25; feature 0061 R5, R6, R11) against a fake AWS whose instances run a fake Setup: an
/// instance per machine, machine-&lt;id&gt;, found by the group's and the machine's tags and refused when only named for
/// it; run at a provision with its network and image, waited for until its agent is online and its bootstrap done;
/// started, stopped and terminated by machine work alone. Harness actions act on one gateway on the machine's running
/// instance, and fail on none or a stopped one, but remove, which forgets the key; the connection key, and a held store
/// key, sealed to the install key Setup makes, so that no command carries a key (R10, R14, ADR-0056).
/// </summary>
public sealed class AwsProviderTests
{
    private static readonly AwsOptions Options = new(FakeAwsCloud.Group);

    internal static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment(
            "eu-west-1",
            null,
            null,
            [
                new ConfiguredSize("small", null, null, "t3.medium", false),
                new ConfiguredSize("arm", null, null, "t4g.medium", true),
                new ConfiguredSize("gone", null, null, "t1.retired", false),
            ]),
    ]);

    private readonly FakeAwsCloud cloud = new();
    private readonly FakeInstances instances = new();
    private readonly ListLogger logger = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
    private AwsImages? images;

    public AwsProviderTests()
    {
        this.cloud.Runner = this.instances.Run;
        this.cloud.Types["eu-west-1"] =
        [
            new AwsType(new ProviderType("t3.medium", new SizeSpecification(2, 4096, 64, null, "x64", "linux")), NitroTpm2: false, Uefi: true),
            new AwsType(new ProviderType("t4g.medium", new SizeSpecification(2, 4096, 64, null, "arm64", "linux")), NitroTpm2: true, Uefi: true),
        ];
    }

    private static string Name => Assignments.Instance;

    private static string Secret => $"harness-{Assignments.Harness}";

    // A removed harness whose archive a restore reads the key of (feature 0036).
    private const string Archived = "5e0b9a7c3d2f41e8b6a4c2d0e8f6a4b2";

    private const string ArchivedSecret = "harness-" + Archived;

    private static string ImageName => "cogito-eu-debian-13-arm64-ami-d13";

    // Phase 2 scenario: provisions M, deploys A and B on it, stops and starts M, removes both and deprovisions M
    [Test]
    public async Task OneInstanceServesTheMachineThroughoutItsLifeStoppedAndStartedOnceThenTerminated()
    {
        var provider = this.Provider();
        var a = Assignments.Harness;
        var b = Assignments.Other;

        await this.Pumped(provider.ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));
        var id = this.cloud.Instances.Values.Single().Id;
        await this.Pumped(provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: a, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));
        var deployB = new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: b, custody: WorkAssignment.SupervisorCustody));
        await this.Pumped(provider.DeployAsync(deployB, CancellationToken.None));

        await Assert.That(this.cloud.Instances.Keys).IsEquivalentTo([id]);
        await Assert.That(this.instances.Gateway(id, a).Active).IsTrue();
        await Assert.That(this.instances.Gateway(id, b).Active).IsTrue();
        await Assert.That(this.instances.StoreKeys[(id, a)]).IsNotEqualTo(this.instances.StoreKeys[(id, b)]);
        await Assert.That(this.instances.Targets.Where(target => target.Harness == a).Select(target => target.Target)).IsEquivalentTo(
            ["status", "install-key", "install", "status"], CollectionOrdering.Matching);

        await this.Pumped(provider.StopAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop)), CancellationToken.None));
        await Assert.That(this.cloud.Instances[id].State).IsEqualTo(InstanceState.Stopped);
        await this.Pumped(provider.StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None));
        await Assert.That(this.cloud.Instances[id].State).IsEqualTo(InstanceState.Running);

        await this.Pumped(provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, harness: a, keepData: false)), CancellationToken.None));
        await Assert.That(this.cloud.Instances.Keys).IsEquivalentTo([id]);
        await this.Pumped(provider.RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, harness: b, keepData: false)), CancellationToken.None));
        await Assert.That(this.instances.Gateways).IsEmpty();
        await Assert.That(this.cloud.Instances.Keys).IsEquivalentTo([id]);
        await this.Pumped(provider.DeprovisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision)), CancellationToken.None));

        await Assert.That(this.cloud.Run.Count).IsEqualTo(1);
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAwsCloud.StopAsync))).IsEqualTo(1);
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAwsCloud.StartAsync))).IsEqualTo(1);
        await Assert.That(this.cloud.Terminated).IsEquivalentTo([id]);
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Secrets[$"harness-{a}"].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(this.cloud.Secrets[$"harness-{b}"].State).IsEqualTo(SecretState.ScheduledForDeletion);

        // every line about the instance names the machine
        await Assert.That(this.logger.Lines.Where(line => line.Contains($"({id})", StringComparison.Ordinal)).All(line => line.Contains($"machine {Assignments.Machine}", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.logger.Lines.Count(line => line.Contains($"({id})", StringComparison.Ordinal))).IsEqualTo(4);
    }

    // Scenario: A provision runs the machine's instance with the provision's bundle
    [Test]
    public async Task AProvisionRunsTheMachinesInstanceBootstrappedWithItsBundle()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "arm"));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.NetworksMade).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Copied).IsEquivalentTo(["ami-d13"]);
        var image = this.cloud.Images.Values.Single();
        await Assert.That(image.Name).IsEqualTo(ImageName);
        await Assert.That(this.cloud.Deregistered).IsEquivalentTo([(this.cloud.Deregistered.Single().ImageId, false)]);

        var run = this.cloud.Run.Single();
        await Assert.That(run.Machine).IsEqualTo(Assignments.Machine);
        await Assert.That(run.Type).IsEqualTo("t4g.medium");
        await Assert.That(run.Architecture).IsEqualTo("arm64");
        await Assert.That(run.ImageId).IsEqualTo(image.ImageId);
        await Assert.That(run.Network).IsEqualTo(new HarnessNetwork("subnet-eu-west-1", "sg-eu-west-1", true));
        await Assert.That(run.UserData).Contains("amazon-ssm-eu-west-1/latest/debian_arm64/amazon-ssm-agent.deb");
        await Assert.That(run.UserData).Contains(Assignments.Address("1.2.0", "linux-arm64"));

        var instance = this.cloud.Instances.Values.Single();
        await Assert.That(instance.Name).IsEqualTo(Name);
        await Assert.That(instance.Machine).IsEqualTo(Assignments.Machine);
        await Assert.That(instance.State).IsEqualTo(InstanceState.Running);
        await Assert.That(this.Commands()).IsEquivalentTo(["cloud-init"]);
        await Assert.That(work.Reports.Select(report => report.Phase).Distinct()).IsEquivalentTo([MachinePhases.Provisioning]);
        await Assert.That(work.Reports.Any(report => report.Message == $"{Name} ({instance.Id}) is made, with NitroTPM; waiting for its agent and bootstrap.")).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith(
            $"Information: Made {Name} ({instance.Id}) for machine {Assignments.Machine}: t4g.medium in eu-west-1", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AProvisionOfNoSizeRunsTheEnvironmentsDefault()
    {
        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: null)), CancellationToken.None));

        await Assert.That(this.cloud.Run.Single().Type).IsEqualTo("t4g.medium");
    }

    // Scenario: A size without NitroTPM gets Debian's AMI and is a weak host
    [Test]
    public async Task ASizeWithoutNitroTpmGetsDebiansAmiAndIsAWeakHost()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "small"));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        var run = this.cloud.Run.Single();
        await Assert.That(run.ImageId).IsEqualTo("ami-d13x");
        await Assert.That(run.Architecture).IsEqualTo("x64");
        await Assert.That(run.UserData).Contains("debian_amd64/amazon-ssm-agent.deb");
        await Assert.That(run.UserData).Contains(Assignments.Address("1.2.0", "linux-x64"));
        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(this.cloud.Images).IsEmpty();
        await Assert.That(work.Reports.Any(report => report.Message?.Contains("with no TPM", StringComparison.Ordinal) == true)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal) && line.Contains("weak host", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: Debian's AMI already supports a TPM
    [Test]
    public async Task DebiansAmiWithTpmSupportIsUsedAsItIs()
    {
        this.cloud.Debian[("eu-west-1", "arm64")] = new SourceImage("ami-d13", "arm64", TpmSupport: true);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "arm"));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Run.Single().ImageId).IsEqualTo("ami-d13");
        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(work.Reports.Any(report => report.Message?.Contains("with NitroTPM", StringComparison.Ordinal) == true)).IsTrue();
    }

    [Test]
    public async Task AProvisionOfASizeAwsNoLongerOffersFailsNamingItsTypeAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("t1.retired, which AWS doesn't offer");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Run).IsEmpty();
    }

    [Test]
    public async Task AProvisionInNoEnvironmentTheSupervisorDeclaresFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision), environment: "eu-central-1"), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"Machine {Assignments.Machine} is in no environment this supervisor declares: nothing was made.");
        await Assert.That(this.cloud.Run).IsEmpty();
    }

    // ADR-0077: a provision with no version fails, before anything is asked of AWS
    [Test]
    public async Task AProvisionWithNoVersionFailsAndAsksNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, version: null)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("No version is current");
        await Assert.That(this.cloud.Calls).IsEmpty();
    }

    // Scenario: A provision of a machine whose instance is there and bootstrapped is done, nothing made
    [Test]
    public async Task AProvisionRepeatedFindsTheInstanceAndEndsDone()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision));

        await this.Pumped(this.Provider().ProvisionAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Run).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StartAsync));
        await Assert.That(this.Commands()).IsEquivalentTo(["cloud-init"]);
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"{Name} ({instance.Id}) is made and bootstrapped: t4g.medium in eu-west-1.");
    }

    [Test]
    public async Task AProvisionOfAMachineWhoseInstanceIsStoppedStartsIt()
    {
        var instance = this.cloud.Add(Assignments.Machine, InstanceState.Stopped);

        await this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None));

        await Assert.That(this.cloud.Run).IsEmpty();
        await Assert.That(this.cloud.Instances[instance.Id].State).IsEqualTo(InstanceState.Running);
    }

    // Scenario: An instance named for the machine but tagged as another's is never touched
    [Test]
    [Arguments(true, MachineAssignment.Provision)]
    [Arguments(true, MachineAssignment.Start)]
    [Arguments(true, MachineAssignment.Stop)]
    [Arguments(true, MachineAssignment.Deprovision)]
    [Arguments(true, MachineAssignment.Maintain)]
    [Arguments(false, WorkAssignment.Deploy)]
    [Arguments(false, WorkAssignment.Update)]
    [Arguments(false, WorkAssignment.Restart)]
    [Arguments(false, WorkAssignment.Remove)]
    public async Task AnInstanceTaggedAsAnotherMachinesIsNeverTouched(bool machineWork, string action)
    {
        var another = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Machine, tag: another);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => machineWork ? this.Work(action) : this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in eu-west-1 is tagged cogito-machine={another}, not machine {Assignments.Machine}'s: nothing was done.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAwsCloud.FindAsync)]);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name} (", StringComparison.Ordinal) && line.Contains("does not act on it", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(null)]
    [Arguments("another")]
    public async Task AnInstanceNamedForTheMachineButNotTaggedWithTheGroupIsNeverTouched(string? group)
    {
        this.cloud.Add(Assignments.Machine, group: group);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(MachineAssignment.Deprovision));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in eu-west-1 is tagged cogito-group={group ?? "(none)"}, not group {FakeAwsCloud.Group}'s: nothing was done.");
        await Assert.That(this.cloud.Terminated).IsEmpty();
    }

    // Scenario: An SSM Agent that never comes online on a new instance
    [Test]
    public async Task AnAgentNeverOnlineOnANewInstanceTerminatesItAfterTenMinutes()
    {
        this.cloud.AgentOnline = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("was not online within 10 minutes of its making, so it was terminated: the next attempt makes it again");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    public async Task AnAgentNeverOnlineOnAnInstanceFoundFailsTheActionAndLeavesIt()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentOnline = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"{Name}'s SSM Agent was not online within 10 minutes.");
        await Assert.That(this.cloud.Instances).IsNotEmpty();
    }

    // Scenario: A bootstrap that failed is undone
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABootstrapThatFailedTerminatesTheInstance(bool launcherPlaced)
    {
        this.instances.Bootstrap = 1;
        this.instances.LauncherPlaced = launcherPlaced;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("so it was terminated: the next attempt makes it again");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name} (", StringComparison.Ordinal) && line.Contains("'s bootstrap failed", StringComparison.Ordinal))).IsTrue();
    }

    // Spec 0061 R6: an instance found at provision may hold the machine's harnesses: a failed bootstrap leaves it
    [Test]
    public async Task ABootstrapThatFailedOnAnInstanceFoundLeavesIt()
    {
        this.cloud.Add(Assignments.Machine);
        this.instances.Bootstrap = 1;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith("it was there already, and is kept: the platform deprovisions the machine and provisions it again.");
        await Assert.That(this.cloud.Instances).IsNotEmpty();
    }

    // #44: before a failed bootstrap's instance is terminated, the end of cloud-init's log is read; the log keeps all of
    // it with cloud-init's status, and the failure ends with its last lines
    [Test]
    public async Task ABootstrapThatFailedReadsCloudInitsLogBeforeTerminating()
    {
        this.instances.Bootstrap = 1;
        this.instances.CloudInitLog = "Fetching the bundle.\ntar: gateway/lib/libicu.so: Cannot write: No space left on device\nbootstrap: unpacking the bundle failed.\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith(
            "so it was terminated: the next attempt makes it again. It ended: Fetching the bundle. | tar: gateway/lib/libicu.so: Cannot write: No space left on device | bootstrap: unpacking the bundle failed.");
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.TerminateAsync))).IsGreaterThan(this.cloud.Calls.LastIndexOf(nameof(IAwsCloud.SendAsync)));
        await Assert.That(this.cloud.Sent.Select(sent => sent.Commands)).Contains(AwsProvider.BootstrapLogScript);
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith("Warning: ", StringComparison.Ordinal)
            && line.Contains("cloud-init status said:\nstatus: error\n", StringComparison.Ordinal)
            && line.Contains("No space left on device\nbootstrap: unpacking the bundle failed.", StringComparison.Ordinal))).IsTrue();
    }

    // #44: an agent never online: the console's output is read before the instance is terminated
    [Test]
    public async Task AnAgentNeverOnlineReadsTheConsoleBeforeTerminating()
    {
        this.cloud.AgentOnline = false;
        this.cloud.ConsoleOutput = "[  OK  ] Reached target cloud-init.target.\r\nE: gpgv: not found\r\n";

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith("the next attempt makes it again. It ended: [  OK  ] Reached target cloud-init.target. | E: gpgv: not found");
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.ConsoleOutputAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.TerminateAsync)));
        await Assert.That(this.logger.Lines.Any(line => line.Contains("Its console output:\n[  OK  ] Reached target cloud-init.target.", StringComparison.Ordinal))).IsTrue();
    }

    // #44: a console AWS won't give is logged, and the instance is terminated as before
    [Test]
    public async Task AConsoleThatCannotBeReadLeavesTheFailureAsItIs()
    {
        this.cloud.AgentOnline = false;
        this.cloud.ConsoleFailure = new WorkFailedException("AWS refused to read the console output: UnauthorizedOperation: not allowed.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision)), CancellationToken.None)));

        await Assert.That(failed!.Message).EndsWith("so it was terminated: the next attempt makes it again.");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.Contains("console output could not be read: AWS refused", StringComparison.Ordinal))).IsTrue();
    }

    // #44: a failure keeps within 500 characters: the last lines that fit, the last cut from its start if it alone doesn't
    [Test]
    public async Task AFailureEndsWithTheLastLinesThatFit()
    {
        var failure = new string('f', 400);

        var fitted = AwsProvider.EndingWith(failure, string.Join('\n', Enumerable.Range(1, 50).Select(line => $"line {line:00}")));
        var cut = AwsProvider.EndingWith(failure, "first\n" + new string('x', 200) + "END");

        await Assert.That(fitted.Length).IsLessThanOrEqualTo(AwsProvider.MaxFailureMessage);
        await Assert.That(fitted).EndsWith("line 49 | line 50");
        await Assert.That(fitted).DoesNotContain("line 01");
        await Assert.That(cut.Length).IsEqualTo(AwsProvider.MaxFailureMessage);
        await Assert.That(cut).EndsWith("xxEND");
        await Assert.That(cut).Contains(" It ended: …x");
        await Assert.That(AwsProvider.EndingWith(failure, " \n ")).IsEqualTo(failure);
    }

    // Scenario: AWS has no capacity for the type
    [Test]
    public async Task AwsWithNoCapacityFailsTheProvisionWithItsMessageLeavingOnlyTheNetworkAndImage()
    {
        this.cloud.RunFailure = new WorkFailedException(
            "AWS refused to run machine's instance in eu-west-1: InsufficientInstanceCapacity: We currently do not have sufficient t4g.medium capacity.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Provision, size: "arm")), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("InsufficientInstanceCapacity");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Images.Values.Select(image => image.Name)).IsEquivalentTo([ImageName]);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    // Scenario: A deploy installs the harness's gateway on its machine's instance
    [Test]
    public async Task ADeployInstallsTheGatewayOnTheMachinesInstanceSealingTheConnectionKey()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Run).IsEmpty();
        await Assert.That(this.Commands()).IsEquivalentTo(["status", "fetch", "install-key", "install", "delete", "status"], CollectionOrdering.Matching);
        await Assert.That(this.instances.Fetched).IsEquivalentTo([Assignments.Sha256("1.2.0", "linux-arm64")]);
        var install = FakeInstances.ArgumentsOf(this.cloud.Sent.Single(sent => FakeInstances.ArgumentsOf(sent.Commands)?[0] == "install").Commands)!;
        await Assert.That(install).Contains("--key-sealed");
        await Assert.That(install).DoesNotContain("--key");
        await Assert.That(install).DoesNotContain("--store-key-sealed");
        await Assert.That(this.instances.ConnectionKeys[(instance.Id, Assignments.Harness)]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.cloud.Sent.Any(sent => sent.Commands.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: A deploy given again changes nothing
    [Test]
    public async Task ADeployGivenAgainDoesNothingNew()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.Commands()).IsEquivalentTo(["status", "status"], CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: A deploy on a machine with no server fails, and nothing is made
    [Test]
    public async Task ADeployOnAMachineWithNoServerFailsAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RunAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.EnsureNetworkAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
        await Assert.That(this.cloud.Instances).IsEmpty();
    }

    [Test]
    [Arguments(WorkAssignment.Update)]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Stop)]
    public async Task EveryOtherHarnessActionOnAMachineWithNoServerFails(string action)
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
    }

    // Scenario: A harness action on a stopped machine fails, remove included, and starts nothing
    [Test]
    [Arguments(WorkAssignment.Deploy)]
    [Arguments(WorkAssignment.Update)]
    [Arguments(WorkAssignment.Restart)]
    [Arguments(WorkAssignment.Start)]
    [Arguments(WorkAssignment.Stop)]
    [Arguments(WorkAssignment.Remove)]
    public async Task AHarnessActionOnAStoppedInstanceFails(string action)
    {
        this.cloud.Add(Assignments.Machine, InstanceState.Stopped);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StartAsync));
        await Assert.That(this.cloud.Sent).IsEmpty();
        await Assert.That(this.cloud.Secrets[Secret].State).IsEqualTo(SecretState.Present);
    }

    // Scenario: A supervisor-custody deploy makes the key and seals it to the instance
    [Test]
    public async Task ASupervisorCustodyDeployMakesTheKeyAndSealsItToTheInstance()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        var secret = this.cloud.Secrets[Secret];
        await Assert.That(Convert.FromBase64String(secret.Value).Length).IsEqualTo(32);
        await Assert.That(secret.Tags).IsEquivalentTo(new Dictionary<string, string> { ["cogito-harness"] = Assignments.Harness, ["cogito-group"] = FakeAwsCloud.Group });

        var install = FakeInstances.ArgumentsOf(this.cloud.Sent.Single(sent => FakeInstances.ArgumentsOf(sent.Commands)?[0] == "install").Commands)!;
        await Assert.That(install).Contains("--key-sealed");
        await Assert.That(install).Contains("--store-key-sealed");
        await Assert.That(install.Any(argument => argument.Contains("harness-", StringComparison.Ordinal) || argument.Contains("secretsmanager", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Harness)]).IsEqualTo(secret.Value);
        await Assert.That(this.instances.ConnectionKeys[(instance.Id, Assignments.Harness)]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.cloud.Sent.Any(sent => sent.Commands.Contains(secret.Value, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(secret.Value, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines).Contains($"Information: Made harness {Assignments.Harness}'s store key, {Secret}, in Secrets Manager in eu-west-1.");
    }

    // Feature 0061: two harnesses on one machine each have their own key, sealed to their own install, and neither's
    // deploy touches the other's gateway
    [Test]
    public async Task TwoHarnessesOnOneInstanceEachHaveTheirOwnKeyAndGateway()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var provider = this.Provider();

        await this.Pumped(provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));
        var before = this.instances.Targets.Count;
        await this.Pumped(provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, harness: Assignments.Other, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Run).IsEmpty();
        await Assert.That(this.instances.Targets.Skip(before).All(target => target.Harness == Assignments.Other)).IsTrue();
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Harness)]).IsEqualTo(this.cloud.Secrets[Secret].Value);
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Other)]).IsEqualTo(this.cloud.Secrets[$"harness-{Assignments.Other}"].Value);
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Harness)]).IsNotEqualTo(this.instances.StoreKeys[(instance.Id, Assignments.Other)]);
        await Assert.That(this.instances.Gateway(instance.Id, Assignments.Harness).Active).IsTrue();
    }

    // Scenario: A harness deployed again on a new machine is given the same key
    [Test]
    public async Task AKeptKeyIsGivenToTheInstallAsItIs()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[Secret].Value).IsEqualTo("the-held-key");
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Harness)]).IsEqualTo("the-held-key");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
    }

    [Test]
    public async Task AKeyScheduledForDeletionIsRestoredNotMadeAgain()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.ScheduledForDeletion);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[Secret].State).IsEqualTo(SecretState.Present);
        await Assert.That(this.instances.StoreKeys.Values.Single()).IsEqualTo("the-held-key");
    }

    [Test]
    public async Task AHeldKeyIsNotReadWhenNothingIsInstalled()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.SecretsRead).IsEmpty();
        await Assert.That(this.instances.Targets.Select(target => target.Target)).DoesNotContain("install-key");
    }

    // ADR-0075: a harness stopped leaves its machine's instance running
    [Test]
    public async Task StoppingAHarnessStopsItsGatewayAndLeavesTheInstanceRunning()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        this.instances.Gateways[(instance.Id, Assignments.Other)] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Pumped(this.Provider().StopAsync(work, CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.instances.Gateway(instance.Id, Assignments.Harness).Active).IsFalse();
        await Assert.That(this.instances.Gateway(instance.Id, Assignments.Other).Active).IsTrue();
        await Assert.That(this.cloud.Instances[instance.Id].State).IsEqualTo(InstanceState.Running);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StopAsync));
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
    }

    [Test]
    public async Task StartingAHarnessStartsItsGatewayAlone()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Pumped(this.Provider().StartAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StartAsync));
        await Assert.That(this.instances.Targets.Select(target => target.Target)).Contains("start");
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: Removing one harness purges its gateway, deletes its key and keeps the instance
    [Test]
    public async Task RemovingAHarnessPurgesItsGatewayDeletesItsKeyAndKeepsTheInstance()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.instances.Gateways[(instance.Id, Assignments.Other)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: false));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "purge"], CollectionOrdering.Matching);
        await Assert.That(this.instances.Gateways.Keys).IsEquivalentTo([(instance.Id, Assignments.Other)]);
        await Assert.That(this.cloud.Instances.ContainsKey(instance.Id)).IsTrue();
        await Assert.That(this.cloud.Terminated).IsEmpty();
        await Assert.That(this.cloud.Secrets[Secret].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(work.Reports[^1]).IsEqualTo((WorkPhases.Gone, $"Harness {Assignments.Harness}'s gateway is removed from {Name}, and its store key, {Secret}, is scheduled for deletion.", (string?)null));
    }

    // Scenario: A remove on a machine deprovisioned first deletes the key and is gone
    [Test]
    public async Task RemovingAHarnessOfAMachineWithNoServerDeletesItsKeyAndIsGone()
    {
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo(
            (WorkPhases.Gone, $"There is no server for machine {Assignments.Machine}, and its store key, {Secret}, is scheduled for deletion.", (string?)null));
        await Assert.That(this.cloud.Secrets[Secret].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.TerminateAsync));
    }

    [Test]
    public async Task RemovingAHarnessWithNothingLeftIsDone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Gone, $"There is no server for machine {Assignments.Machine}.", (string?)null));
    }

    // Feature 0036 R7. Scenario: A removal told to keep the key keeps it, whatever keep_data says
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARemovalToldToKeepTheKeyKeepsIt(bool keepData)
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.cloud.Secrets[Secret] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData, custody: WorkAssignment.SupervisorCustody, keepKey: true));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).Contains(keepData ? "uninstall" : "purge");
        await Assert.That(this.cloud.Secrets[Secret].State).IsEqualTo(SecretState.Present);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.DeleteSecretAsync));
        await Assert.That(work.Reports[^1].Message).EndsWith($", and its store key, {Secret}, is kept.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness deletes the key it read
    [Test]
    public async Task RemovingARestoredHarnessDeletesTheKeyItRead()
    {
        this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Secrets[ArchivedSecret].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(this.cloud.Secrets.ContainsKey(Secret)).IsFalse();
        await Assert.That(work.Reports.Single().Message).EndsWith($", and its store key, {ArchivedSecret}, is scheduled for deletion.");
    }

    // Feature 0036 R5, R6. Scenario: A restore reads the key it names and makes none
    [Test]
    public async Task ARestoreReadsTheKeyItNamesAndMakesNone()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
        await Assert.That(this.cloud.Secrets.Keys).IsEquivalentTo([ArchivedSecret]);
        await Assert.That(this.cloud.SecretsRead).IsEquivalentTo([ArchivedSecret]);
        await Assert.That(this.instances.StoreKeys[(instance.Id, Assignments.Harness)]).IsEqualTo("the-archived-key");
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Using harness {Assignments.Harness}'s store key, {ArchivedSecret}, in Secrets Manager in eu-west-1; none is made.")).IsTrue();
    }

    // Feature 0036 R5. Scenarios: A restore whose key is absent, or deleted, fails before anything is installed
    [Test]
    [Arguments(false, "is not in Secrets Manager in eu-west-1: copy it there under that name")]
    [Arguments(true, "is deleted from Secrets Manager in eu-west-1: recover it to restore from it")]
    public async Task ARestoreWhoseKeyIsNotThereFailsBeforeAnythingIsInstalled(bool deleted, string why)
    {
        this.cloud.Add(Assignments.Machine);
        if (deleted)
        {
            this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.ScheduledForDeletion);
        }

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"Harness {Assignments.Harness}'s store key, {ArchivedSecret}, {why}, and the platform's next attempt deploys.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RestoreSecretAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["status"]);
    }

    // Scenario: A machine the platform stops is stopped, and one stopped already is done
    [Test]
    public async Task StoppingAMachineStopsItsInstance()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Pumped(this.Provider().StopAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances[instance.Id].State).IsEqualTo(InstanceState.Stopped);
        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Stopping, $"Stopping {Name} ({instance.Id})."));
        await Assert.That(this.cloud.Sent).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Stopped {Name} ({instance.Id}) for machine {Assignments.Machine}", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task StoppingAMachineStoppedAlreadyIsDone()
    {
        var instance = this.cloud.Add(Assignments.Machine, InstanceState.Stopped);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Stop));

        await this.Provider().StopAsync(work, CancellationToken.None);

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StopAsync));
        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Stopping, $"{Name} ({instance.Id}) is stopped already."));
    }

    [Test]
    public async Task StartingAMachineStartsItsInstanceAndWaitsForItsAgent()
    {
        var instance = this.cloud.Add(Assignments.Machine, InstanceState.Stopped);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start));

        await this.Pumped(this.Provider().StartAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances[instance.Id].State).IsEqualTo(InstanceState.Running);
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.StartAsync))).IsLessThan(this.cloud.Calls.LastIndexOf(nameof(IAwsCloud.AgentOnlineAsync)));
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Starting);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    public async Task StartingAMachineRunningAlreadyIsDone()
    {
        this.cloud.Add(Assignments.Machine);

        await this.Pumped(this.Provider().StartAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Start)), CancellationToken.None));

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StartAsync));
    }

    [Test]
    [Arguments(MachineAssignment.Start)]
    [Arguments(MachineAssignment.Stop)]
    [Arguments(MachineAssignment.Maintain)]
    [Arguments(MachineAssignment.Update)]
    [Arguments(MachineAssignment.Reboot)]
    public async Task MachineWorkOnAMachineWithNoServerFails(string action)
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(action));

        await Assert.That(failed!.Message).IsEqualTo($"There is no server for machine {Assignments.Machine}: the platform provisions it first.");
    }

    // Scenario: Deprovisioning a machine terminates its instance, whatever it holds; one with none is done
    [Test]
    public async Task DeprovisioningAMachineTerminatesItsInstanceKeepingTheNetworkAndImage()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        this.instances.Gateways[(instance.Id, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.cloud.Networks.Add("eu-west-1");
        var image = this.cloud.AddImage("eu-west-1", ImageName, "ami-d13", "snap-1", ImageState.Available);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));

        await this.Pumped(this.Provider().DeprovisionAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Removing);
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Images.ContainsKey(image.ImageId)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Terminated {Name} ({instance.Id}) for machine {Assignments.Machine}", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task DeprovisioningAMachineWithNoInstanceIsDone()
    {
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Deprovision));

        await this.Provider().DeprovisionAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((MachinePhases.Removing, $"There is no {Name} in group {FakeAwsCloud.Group}: it is terminated already."));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.TerminateAsync));
    }

    // Scenario: A reboot restarts the instance through EC2
    [Test]
    public async Task ARebootRestartsTheInstanceThroughEc2AndAwaitsItsAgent()
    {
        var instance = this.cloud.Add(Assignments.Machine);
        var work = new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot));

        await this.Pumped(this.Provider().RebootAsync(work, CancellationToken.None));

        await Assert.That(work.Reports.Single().Phase).IsEqualTo(MachinePhases.Rebooting);
        await Assert.That(this.cloud.Rebooted).IsEquivalentTo([instance.Id]);
        await Assert.That(this.cloud.Calls.LastIndexOf(nameof(IAwsCloud.AgentOnlineAsync))).IsGreaterThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.RebootAsync)));
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    public async Task AnAgentNotBackAfterARebootIsLogged()
    {
        this.cloud.Add(Assignments.Machine);
        this.cloud.AgentOnlineAfterReboot = false;

        await this.Pumped(this.Provider().RebootAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot)), CancellationToken.None));

        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal)
            && line.Contains($"machine {Assignments.Machine} is read at its next read", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task MaintenanceConfiguresThroughSetup()
    {
        this.cloud.Add(Assignments.Machine);

        await this.Pumped(this.Provider().MaintainAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Maintain)), CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["machine-configure"]);
    }

    [Test]
    [Arguments(MachineAssignment.Maintain)]
    [Arguments(MachineAssignment.Update)]
    [Arguments(MachineAssignment.Reboot)]
    public async Task UpkeepOfAStoppedMachineFailsAndStartsNothing(string action)
    {
        this.cloud.Add(Assignments.Machine, InstanceState.Stopped);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Work(action));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} is stopped: the platform starts it first.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.StartAsync));
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    // R16, ADR-0076: a held machine's instance is read when it runs, in the region its location names, and not when it
    // is stopped or not there
    [Test]
    public async Task ARunningMachineIsReadAndAStoppedOrMissingOneIsNot()
    {
        var stopped = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Machine);
        this.cloud.Add(stopped, InstanceState.Stopped);
        var provider = this.Provider();
        var location = Assignments.Location("eu-west-1");

        var running = await provider.StatusAsync(new Machine(Assignments.Machine, location), CancellationToken.None);
        var notRunning = await provider.StatusAsync(new Machine(stopped, location), CancellationToken.None);
        var missing = await provider.StatusAsync(new Machine(Guid.NewGuid().ToString("N"), location), CancellationToken.None);

        await Assert.That(running).IsEqualTo(this.instances.Machine);
        await Assert.That(notRunning).IsNull();
        await Assert.That(missing).IsNull();
        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["machine-status"]);
    }

    [Test]
    public async Task AMachineAtALocationNoEnvironmentNamesIsLookedForInEveryRegion()
    {
        this.cloud.Add(Assignments.Machine);

        var status = await this.Provider().StatusAsync(new Machine(Assignments.Machine, Assignments.Location("eu-central-1")), CancellationToken.None);

        await Assert.That(status).IsEqualTo(this.instances.Machine);
    }

    // Advances the fake time while the action waits on it (an image, an agent), until it ends.
    private async Task Pumped(Task acting)
    {
        while (!acting.IsCompleted)
        {
            this.time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }

        await acting;
    }

    private IEnumerable<string> Commands() =>
        this.cloud.Sent.Select(sent =>
            sent.Commands == AwsProvider.ReadyScript ? "cloud-init"
            : sent.Commands.EndsWith(VmBundles.Script, StringComparison.Ordinal) ? (sent.Commands.Contains("BUNDLE_ACTION='fetch'", StringComparison.Ordinal) ? "fetch" : "delete")
            : FakeInstances.ArgumentsOf(sent.Commands)?[0] ?? sent.Commands);

    // A harness action on Assignments' machine, as the platform gives it.
    private Task Act(string action)
    {
        var provider = this.Provider();
        var work = new FakeWork(Assignments.Of(action));
        return action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Remove => provider.RemoveAsync(work, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
    }

    // A piece of machine work on Assignments' machine, as the platform gives it.
    private Task Work(string action)
    {
        var provider = this.Provider();
        return action switch
        {
            MachineAssignment.Provision => provider.ProvisionAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Start => provider.StartAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Stop => provider.StopAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Deprovision => provider.DeprovisionAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Maintain => provider.MaintainAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Update => provider.UpdateAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            MachineAssignment.Reboot => provider.RebootAsync(new FakeMachineWork(FakeMachineWork.Of(action)), CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
    }

    // Feature 0048, F3 (ADR-0065): an environment's location is the account STS names, the group and the region's; the
    // account is asked once
    [Test]
    public async Task AnEnvironmentsLocationIsItsAccountGroupAndRegions()
    {
        var provider = this.Provider();

        var location = await provider.LocationAsync(Catalogue.Environments[0], CancellationToken.None);
        var again = await provider.LocationAsync(Catalogue.Environments[0], CancellationToken.None);

        await Assert.That(location).IsEqualTo(Locations.OfScope("aws", "123456789012", FakeAwsCloud.Group, "eu-west-1"));
        await Assert.That(again).IsEqualTo(location);
        await Assert.That(this.cloud.Calls.Count(call => call == nameof(IAwsCloud.AccountAsync))).IsEqualTo(1);
    }

    // Scenario: two aws groups in one account are two environments
    [Test]
    public async Task AnotherAccountIsAnotherLocation()
    {
        var ours = await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None);
        this.cloud.Account = "210987654321";

        await Assert.That(await this.Provider().LocationAsync(Catalogue.Environments[0], CancellationToken.None)).IsNotEqualTo(ours);
        await Assert.That(Locations.OfScope("aws", "123456789012", "other", "eu-west-1")).IsNotEqualTo(ours);
    }

    // Scenario: the cloud cannot be reached at start: no location, so no catalogue, until it can be
    [Test]
    public async Task WithoutTheAccountThereIsNoLocationYet()
    {
        this.cloud.AuthenticationFailure = new InvalidOperationException("no credentials");
        var provider = this.Provider();

        await Assert.That(async () => { await provider.LocationAsync(Catalogue.Environments[0], CancellationToken.None); }).Throws<InvalidOperationException>();

        this.cloud.AuthenticationFailure = null;
        await Assert.That(await provider.LocationAsync(Catalogue.Environments[0], CancellationToken.None)).IsEqualTo(Locations.OfScope("aws", "123456789012", FakeAwsCloud.Group, "eu-west-1"));
    }

    private AwsProvider Provider()
    {
        this.images ??= new AwsImages(this.cloud, Options, this.logger, this.time);
        return new AwsProvider(
            this.cloud,
            new ProviderContext(new ConfigurationBuilder().Build(), Path.GetTempPath(), this.logger, Catalogue),
            Options,
            new AwsSizes(this.cloud, this.time),
            this.images,
            new SecretsManagerHarnessKeys(this.cloud, Options, "eu-west-1"),
            this.logger,
            this.time);
    }
}
