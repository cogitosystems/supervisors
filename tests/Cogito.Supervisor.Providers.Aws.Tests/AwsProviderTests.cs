using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>
/// The aws provider's actions (R4 to R16, R25) against a fake AWS whose instances run a fake Setup: an instance per
/// harness, found by the group's and the harness's tags and refused when only named for it, made with its network and
/// image, waited for until its agent is online and its bootstrap done, started before Setup runs and stopped when its
/// harness is left stopped, and terminated to remove it; the connection key, and a held store key, sealed to the install
/// key Setup makes, so that no command carries a key (R10, R14, ADR-0056); and its machines are its harnesses' instances.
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

    private static string Name => $"harness-{Assignments.Harness}";

    // A removed harness whose archive a restore reads the key of (feature 0036).
    private const string Archived = "5e0b9a7c3d2f41e8b6a4c2d0e8f6a4b2";

    private const string ArchivedSecret = "harness-" + Archived;

    private static string ImageName => "cogito-eu-debian-13-arm64-ami-d13";

    // Scenario: A first deploy makes the harness's instance and installs its gateway
    [Test]
    public async Task AFirstDeployMakesTheInstanceAndInstallsItsGatewaySealingTheConnectionKey()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm"));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.NetworksMade).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Copied).IsEquivalentTo(["ami-d13"]);
        var image = this.cloud.Images.Values.Single();
        await Assert.That(image.Name).IsEqualTo(ImageName);
        await Assert.That(this.cloud.Deregistered).IsEquivalentTo([(this.cloud.Deregistered.Single().ImageId, false)]);

        var run = this.cloud.Run.Single();
        await Assert.That(run.Type).IsEqualTo("t4g.medium");
        await Assert.That(run.Architecture).IsEqualTo("arm64");
        await Assert.That(run.ImageId).IsEqualTo(image.ImageId);
        await Assert.That(run.Network).IsEqualTo(new HarnessNetwork("subnet-eu-west-1", "sg-eu-west-1", true));
        await Assert.That(run.UserData).Contains("amazon-ssm-eu-west-1/latest/debian_arm64/amazon-ssm-agent.deb");
        await Assert.That(run.UserData).Contains(Assignments.Address("1.2.0", "linux-arm64"));
        await Assert.That(run.UserData).DoesNotContain(FakeWork.Key);

        var id = this.cloud.Instances.Values.Single().Id;
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning && report.Reference == $"{Name} (eu-west-1, t4g.medium, {id}, TPM)")).IsTrue();

        await Assert.That(this.Commands()).IsEquivalentTo(
            ["cloud-init", "status", "fetch", "install-key", "install", "delete", "status"], CollectionOrdering.Matching);
        var install = FakeInstances.ArgumentsOf(this.cloud.Sent.Single(sent => FakeInstances.ArgumentsOf(sent.Commands)?[0] == "install").Commands)!;
        await Assert.That(install).Contains("--key-sealed");
        await Assert.That(install).DoesNotContain("--key");
        await Assert.That(install).DoesNotContain("--store-key-sealed");
        await Assert.That(this.instances.ConnectionKeys[id]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.cloud.Sent.Any(sent => sent.Commands.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(FakeWork.Key, StringComparison.Ordinal))).IsFalse();

        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Made {Name} ({id}) for harness {Assignments.Harness}: t4g.medium in eu-west-1", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ADeployOfNoSizeMakesTheEnvironmentsDefault()
    {
        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: null)), CancellationToken.None));

        await Assert.That(this.cloud.Run.Single().Type).IsEqualTo("t4g.medium");
    }

    // Scenario: A size without NitroTPM gets Debian's AMI and is a weak host
    [Test]
    public async Task ASizeWithoutNitroTpmGetsDebiansAmiAndIsAWeakHost()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "small"));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        var run = this.cloud.Run.Single();
        await Assert.That(run.ImageId).IsEqualTo("ami-d13x");
        await Assert.That(run.Architecture).IsEqualTo("x64");
        await Assert.That(run.UserData).Contains("debian_amd64/amazon-ssm-agent.deb");
        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(this.cloud.Images).IsEmpty();
        await Assert.That(work.Reports.Any(report => report.Reference?.EndsWith(", no TPM)", StringComparison.Ordinal) == true)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal) && line.Contains("weak host", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: Debian's AMI already supports a TPM
    [Test]
    public async Task DebiansAmiWithTpmSupportIsUsedAsItIs()
    {
        this.cloud.Debian[("eu-west-1", "arm64")] = new SourceImage("ami-d13", "arm64", TpmSupport: true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm"));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Run.Single().ImageId).IsEqualTo("ami-d13");
        await Assert.That(this.cloud.Copied).IsEmpty();
        await Assert.That(work.Reports.Any(report => report.Reference?.EndsWith(", TPM)", StringComparison.Ordinal) == true)).IsTrue();
    }

    [Test]
    public async Task ADeployOfASizeAwsNoLongerOffersFailsNamingItsTypeAndMakesNothing()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "gone")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("t1.retired, which AWS doesn't offer");
        await Assert.That(this.cloud.NetworksMade).IsEmpty();
        await Assert.That(this.cloud.Run).IsEmpty();
    }

    [Test]
    public async Task ADeployToARegionTheCatalogueDoesNotDeclareFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, environment: "eu-central-1")), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("names no environment");
        await Assert.That(this.cloud.Run).IsEmpty();
    }

    // Scenario: A deploy given again finds the instance and does nothing new
    [Test]
    public async Task ADeployGivenAgainFindsTheInstanceAndDoesNothingNew()
    {
        var instance = this.cloud.Add(Assignments.Harness);
        this.instances.Gateways[instance.Id] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm"));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Run).IsEmpty();
        await Assert.That(work.KeysAsked).IsEqualTo(0);
        await Assert.That(this.Commands()).IsEquivalentTo(["cloud-init", "status", "status"], CollectionOrdering.Matching);
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: An instance named for the harness but not tagged for the group is never touched
    [Test]
    [Arguments(WorkAssignment.Deploy, null, "")]
    [Arguments(WorkAssignment.Update, null, "")]
    [Arguments(WorkAssignment.Restart, null, "")]
    [Arguments(WorkAssignment.Stop, null, "")]
    [Arguments(WorkAssignment.Start, null, "")]
    [Arguments(WorkAssignment.Remove, null, "")]
    [Arguments(WorkAssignment.Remove, "another", "")]
    [Arguments(WorkAssignment.Stop, FakeAwsCloud.Group, null)]
    public async Task AnInstanceNamedForTheHarnessButNotTaggedAsItsIsNeverTouched(string action, string? group, string? harness)
    {
        this.cloud.Add(Assignments.Harness, group: group, tag: harness);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Act(action, new FakeWork(Assignments.Of(action))));

        await Assert.That(failed!.Message).IsEqualTo($"{Name} in eu-west-1 is not this harness's instance: nothing was done.");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAwsCloud.FindAsync)]);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name} (", StringComparison.Ordinal) && line.Contains("it is not acted on", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: An SSM Agent that never comes online on a new instance
    [Test]
    public async Task AnAgentNeverOnlineOnANewInstanceTerminatesItAfterTenMinutes()
    {
        this.cloud.AgentOnline = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("was not online within 10 minutes of its making, so it was terminated: the next attempt makes it again");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    [Test]
    public async Task AnAgentNeverOnlineOnAnInstanceFoundFailsTheActionAndLeavesIt()
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.AgentOnline = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("was not online within 10 minutes.");
        await Assert.That(this.cloud.Instances).IsNotEmpty();
    }

    // Scenario: A bootstrap that failed on an empty instance is undone
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABootstrapThatFailedOnAnEmptyInstanceIsUndone(bool launcherPlaced)
    {
        this.instances.Bootstrap = 1;
        this.instances.LauncherPlaced = launcherPlaced;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy)), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("so it was terminated: the next attempt makes it again");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Warning: {Name}'s bootstrap failed", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ABootstrapThatFailedWhereSomethingIsInstalledIsLoggedAndTheActionGoesOn()
    {
        var instance = this.cloud.Add(Assignments.Harness);
        this.instances.Gateways[instance.Id] = new GatewayStatus("1.2.0", "cogito2", true, false);
        this.instances.Bootstrap = 1;
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Pumped(this.Provider().StartAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances.ContainsKey(instance.Id)).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
        await Assert.That(this.logger.Lines.Any(line => line.Contains("going on", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: AWS has no capacity for the type
    [Test]
    public async Task AwsWithNoCapacityFailsTheDeployWithItsMessageLeavingOnlyTheNetworkAndImage()
    {
        this.cloud.RunFailure = new WorkFailedException(
            "AWS refused to run harness's instance in eu-west-1: InsufficientInstanceCapacity: We currently do not have sufficient t4g.medium capacity.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm")), CancellationToken.None)));

        await Assert.That(failed!.Message).Contains("InsufficientInstanceCapacity");
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Images.Values.Select(image => image.Name)).IsEquivalentTo([ImageName]);
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    // Scenario: A supervisor-custody deploy makes the key and seals it to the instance
    [Test]
    public async Task ASupervisorCustodyDeployMakesTheKeyAndSealsItToTheInstance()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, size: "arm", custody: WorkAssignment.SupervisorCustody));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        var secret = this.cloud.Secrets[$"harness-{Assignments.Harness}"];
        await Assert.That(Convert.FromBase64String(secret.Value).Length).IsEqualTo(32);
        await Assert.That(secret.Tags).IsEquivalentTo(new Dictionary<string, string> { ["cogito-harness"] = Assignments.Harness, ["cogito-group"] = FakeAwsCloud.Group });
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.CreateSecretAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.RunAsync)));

        var id = this.cloud.Instances.Values.Single().Id;
        var install = FakeInstances.ArgumentsOf(this.cloud.Sent.Single(sent => FakeInstances.ArgumentsOf(sent.Commands)?[0] == "install").Commands)!;
        await Assert.That(install).Contains("--key-sealed");
        await Assert.That(install).Contains("--store-key-sealed");
        await Assert.That(install.Any(argument => argument.Contains("harness-", StringComparison.Ordinal) || argument.Contains("secretsmanager", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.instances.StoreKeys[id]).IsEqualTo(secret.Value);
        await Assert.That(this.instances.ConnectionKeys[id]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.cloud.Sent.Any(sent => sent.Commands.Contains(secret.Value, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines.Any(line => line.Contains(secret.Value, StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.logger.Lines).Contains($"Information: Made harness {Assignments.Harness}'s store key, harness-{Assignments.Harness}, in Secrets Manager in eu-west-1.");
    }

    // Scenario: An instance made again is given the same key
    [Test]
    public async Task AnInstanceMadeAgainIsGivenTheSameKey()
    {
        this.cloud.Secrets[$"harness-{Assignments.Harness}"] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[$"harness-{Assignments.Harness}"].Value).IsEqualTo("the-held-key");
        await Assert.That(this.instances.StoreKeys[this.cloud.Instances.Values.Single().Id]).IsEqualTo("the-held-key");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
    }

    [Test]
    public async Task AKeyScheduledForDeletionIsRestoredNotMadeAgain()
    {
        this.cloud.Secrets[$"harness-{Assignments.Harness}"] = ("the-held-key", new Dictionary<string, string>(), SecretState.ScheduledForDeletion);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.Secrets[$"harness-{Assignments.Harness}"].State).IsEqualTo(SecretState.Present);
        await Assert.That(this.instances.StoreKeys.Values.Single()).IsEqualTo("the-held-key");
    }

    [Test]
    public async Task AHeldKeyIsNotReadWhenNothingIsInstalled()
    {
        var instance = this.cloud.Add(Assignments.Harness);
        this.cloud.Secrets[$"harness-{Assignments.Harness}"] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        this.instances.Gateways[instance.Id] = new GatewayStatus("1.2.0", "systemd", true, true);

        await this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(this.cloud.SecretsRead).IsEmpty();
        await Assert.That(this.instances.Targets.Select(target => target.Target)).DoesNotContain("install-key");
    }

    [Test]
    public async Task ADeployLeftStoppedStopsTheInstanceAfterSetup()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, run: "stopped"));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances.Values.Single().State).IsEqualTo(InstanceState.Stopped);
        await Assert.That(this.cloud.Calls[^1]).IsEqualTo(nameof(IAwsCloud.StopAsync));
    }

    // Scenario: Stopping a harness stops its instance
    [Test]
    public async Task StoppingAHarnessStopsItsGatewayThenItsInstance()
    {
        var instance = this.cloud.Add(Assignments.Harness);
        this.instances.Gateways[instance.Id] = new GatewayStatus("1.2.0", "cogito2", true, true);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Pumped(this.Provider().StopAsync(work, CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["status", "stop"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Instances[instance.Id].State).IsEqualTo(InstanceState.Stopped);
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Stopped);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Stopped {Name} ({instance.Id})", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: Stopping a harness already stopped changes nothing
    [Test]
    public async Task StoppingAHarnessAlreadyStoppedSendsNothing()
    {
        var instance = this.cloud.Add(Assignments.Harness, InstanceState.Stopped);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Stop, run: "stopped"));

        await this.Pumped(this.Provider().StopAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Sent).IsEmpty();
        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Stopped);
        await Assert.That(work.Reports.Single().Reference).IsEqualTo($"{Name} (eu-west-1, t4g.medium, {instance.Id}, TPM)");
    }

    // Scenario: Starting a harness starts its instance first
    [Test]
    public async Task StartingAHarnessStartsItsInstanceFirst()
    {
        var instance = this.cloud.Add(Assignments.Harness, InstanceState.Stopped);
        this.instances.Gateways[instance.Id] = new GatewayStatus("1.2.0", "cogito2", true, false);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Start));

        await this.Pumped(this.Provider().StartAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.StartAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.AgentOnlineAsync)));
        await Assert.That(this.cloud.Calls.IndexOf(nameof(IAwsCloud.AgentOnlineAsync))).IsLessThan(this.cloud.Calls.IndexOf(nameof(IAwsCloud.SendAsync)));
        await Assert.That(this.instances.Targets.Select(target => target.Target)).Contains("start");
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    [Test]
    public async Task AnActionOtherThanDeployWithNoInstanceFails()
    {
        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().RestartAsync(new FakeWork(Assignments.Of(WorkAssignment.Restart)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"There is no instance for harness {Assignments.Harness}: deploy it first.");
    }

    // Feature 0036 R7. Scenario: A removal told to keep the key keeps it, whatever keep_data says
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARemovalToldToKeepTheKeyKeepsIt(bool keepData)
    {
        this.cloud.Add(Assignments.Harness);
        this.cloud.Secrets[Name] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData, custody: WorkAssignment.SupervisorCustody, keepKey: true));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Secrets[Name].State).IsEqualTo(SecretState.Present);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.DeleteSecretAsync));
        await Assert.That(work.Reports[^1].Message).EndsWith($", and its store key, {Name}, is kept.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness deletes the key it read
    [Test]
    public async Task RemovingARestoredHarnessDeletesTheKeyItRead()
    {
        this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Secrets[ArchivedSecret].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(this.cloud.Secrets.ContainsKey(Name)).IsFalse();
        await Assert.That(work.Reports.Single().Message).EndsWith($", and its store key, {ArchivedSecret}, is scheduled for deletion.");
    }

    // Feature 0036 R5, R6. Scenario: A restore reads the key it names and makes none
    [Test]
    public async Task ARestoreReadsTheKeyItNamesAndMakesNone()
    {
        this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Pumped(this.Provider().DeployAsync(work, CancellationToken.None));

        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
        await Assert.That(this.cloud.Secrets.Keys).IsEquivalentTo([ArchivedSecret]);
        await Assert.That(this.cloud.SecretsRead).IsEquivalentTo([ArchivedSecret]);
        await Assert.That(this.instances.StoreKeys[this.cloud.Instances.Values.Single().Id]).IsEqualTo("the-archived-key");
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Using harness {Assignments.Harness}'s store key, {ArchivedSecret}, in Secrets Manager in eu-west-1; none is made.")).IsTrue();
    }

    // Feature 0036 R5. Scenarios: A restore whose key is absent, or deleted, fails before an instance is made
    [Test]
    [Arguments(false, "is not in Secrets Manager in eu-west-1: copy it there under that name")]
    [Arguments(true, "is deleted from Secrets Manager in eu-west-1: recover it to restore from it")]
    public async Task ARestoreWhoseKeyIsNotThereFailsBeforeAnInstanceIsMade(bool deleted, string why)
    {
        if (deleted)
        {
            this.cloud.Secrets[ArchivedSecret] = ("the-archived-key", new Dictionary<string, string>(), SecretState.ScheduledForDeletion);
        }

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Pumped(this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived)), CancellationToken.None)));

        await Assert.That(failed!.Message).IsEqualTo($"Harness {Assignments.Harness}'s store key, {ArchivedSecret}, {why}, and the platform's next attempt deploys.");
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RestoreSecretAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.CreateSecretAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.RunAsync));
        await Assert.That(this.cloud.Instances).IsEmpty();
    }

    // Scenario: Removing a harness terminates its instance and deletes its key
    [Test]
    public async Task RemovingAHarnessTerminatesItsInstanceAndDeletesItsKey()
    {
        var instance = this.cloud.Add(Assignments.Harness);
        this.cloud.Networks.Add("eu-west-1");
        var image = this.cloud.AddImage("eu-west-1", ImageName, "ami-d13", "snap-1", ImageState.Available);
        this.cloud.Secrets[$"harness-{Assignments.Harness}"] = ("the-held-key", new Dictionary<string, string>(), SecretState.Present);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: true));

        await this.Pumped(this.Provider().RemoveAsync(work, CancellationToken.None));

        await Assert.That(work.Reports.Select(report => report.Phase)).IsEquivalentTo([WorkPhases.Removing, WorkPhases.Gone], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Instances).IsEmpty();
        await Assert.That(this.cloud.Secrets[$"harness-{Assignments.Harness}"].State).IsEqualTo(SecretState.ScheduledForDeletion);
        await Assert.That(work.Reports[^1].Message).EndsWith($", and its store key, harness-{Assignments.Harness}, is scheduled for deletion.");
        await Assert.That(this.cloud.Networks).IsEquivalentTo(["eu-west-1"]);
        await Assert.That(this.cloud.Images.ContainsKey(image.ImageId)).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Information: Terminated {Name} ({instance.Id})", StringComparison.Ordinal))).IsTrue();
    }

    // Scenario: Removing a harness with nothing left is done
    [Test]
    public async Task RemovingAHarnessWithNothingLeftIsDone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single().Phase).IsEqualTo(WorkPhases.Gone);
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAwsCloud.TerminateAsync));
    }

    // Scenario: A reboot restarts the instance through EC2
    [Test]
    public async Task ARebootRestartsTheInstanceThroughEc2AndAwaitsItsAgent()
    {
        var instance = this.cloud.Add(Assignments.Harness);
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
        this.cloud.Add(Assignments.Harness);
        this.cloud.AgentOnlineAfterReboot = false;

        await this.Pumped(this.Provider().RebootAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Reboot)), CancellationToken.None));

        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Warning:", StringComparison.Ordinal) && line.Contains("its machine is read at its next read", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task MachineWorkConfiguresThroughSetup()
    {
        this.cloud.Add(Assignments.Harness);

        await this.Pumped(this.Provider().ConfigureAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Configure)), CancellationToken.None));

        await Assert.That(this.instances.Targets.Select(target => target.Target)).IsEquivalentTo(["machine-configure"]);
    }

    [Test]
    public async Task MachineWorkOnAStoppedHarnesssInstanceFails()
    {
        this.cloud.Add(Assignments.Harness, InstanceState.Stopped);

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() => this.Provider().UpdateAsync(new FakeMachineWork(FakeMachineWork.Of(MachineAssignment.Update)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("is stopped: its harness is stopped");
        await Assert.That(this.cloud.Sent).IsEmpty();
    }

    // R16: the group's instances tagged as a harness's and named for it, in every region of the catalogue.
    [Test]
    public async Task TheMachinesAreTheGroupsHarnessInstances()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(other, InstanceState.Stopped);
        this.cloud.Add(Guid.NewGuid().ToString("N"), group: "another");
        this.cloud.Add(Guid.NewGuid().ToString("N"), tag: "not-a-harness");

        var machines = await this.Provider().MachinesAsync(CancellationToken.None);

        await Assert.That(machines).IsEquivalentTo([Machine.OfHarness(Assignments.Harness), Machine.OfHarness(other)]);
    }

    [Test]
    public async Task ARunningMachineIsReadAndAStoppedOneIsNot()
    {
        var other = Guid.NewGuid().ToString("N");
        this.cloud.Add(Assignments.Harness);
        this.cloud.Add(other, InstanceState.Stopped);
        var provider = this.Provider();

        var running = await provider.StatusAsync(Machine.OfHarness(Assignments.Harness), CancellationToken.None);
        var stopped = await provider.StatusAsync(Machine.OfHarness(other), CancellationToken.None);

        await Assert.That(running).IsEqualTo(this.instances.Machine);
        await Assert.That(stopped).IsNull();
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

    private Task Act(string action, IWorkReporter work)
    {
        var provider = this.Provider();
        return action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, CancellationToken.None),
            WorkAssignment.Update => provider.UpdateAsync(work, CancellationToken.None),
            WorkAssignment.Restart => provider.RestartAsync(work, CancellationToken.None),
            WorkAssignment.Stop => provider.StopAsync(work, CancellationToken.None),
            WorkAssignment.Start => provider.StartAsync(work, CancellationToken.None),
            _ => provider.RemoveAsync(work, CancellationToken.None),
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

        await Assert.That(() => provider.LocationAsync(Catalogue.Environments[0], CancellationToken.None)).Throws<InvalidOperationException>();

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
