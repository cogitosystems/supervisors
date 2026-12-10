using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// Removal and the harness's key in the vault (feature 0031, feature 0036, feature 0010 R23): keys stay per harness, sealed
// to the machine's VM at each install (ADR-0056); a removal forgets the key, whether or not the machine has a VM.
public sealed partial class AzureProviderTests
{
    // Scenario: machine M holding A and B, A removed: A's gateway purged, its key deleted, machine-<M> stays
    [Test]
    public async Task RemovingAHarnessPurgesItsGatewayDeletesItsKeyAndKeepsTheVm()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.vms.Gateways[(Vm, Assignments.Other)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.keys.Keys.Add(Assignments.Harness);
        this.keys.Keys.Add(Assignments.Other);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: false));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "purge"], CollectionOrdering.Matching);
        await Assert.That(this.vms.Gateways.Keys).IsEquivalentTo([(Vm, Assignments.Other)]);
        await Assert.That(this.cloud.Vms.ContainsKey(Vm)).IsTrue();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeleteAsync));
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.DeallocateAsync));
        await Assert.That(this.keys.Keys).IsEquivalentTo([Assignments.Other]);
        await Assert.That(work.Reports[^1]).IsEqualTo(
            (WorkPhases.Gone, $"Harness {Assignments.Harness}'s gateway is removed from {Vm}, and its store key, {Secret}, is deleted.", (string?)null));
    }

    [Test]
    public async Task RemovingAHarnessKeepingItsDataUninstallsIt()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "cogito2", true, true);

        await this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: true)), CancellationToken.None);

        await Assert.That(this.Scripts()).IsEquivalentTo(["status", "uninstall"], CollectionOrdering.Matching);
        await Assert.That(this.cloud.Vms.ContainsKey(Vm)).IsTrue();
    }

    // Scenario: machine M deprovisioned, its server gone: B's remove deletes B's key and ends gone
    [Test]
    public async Task RemovingAHarnessOfAMachineWithNoServerDeletesItsKeyAndIsGone()
    {
        this.keys.Keys.Add(Assignments.Harness);
        this.cloud.Grants[Secret] = [FakeAzureCloud.PrincipalOf(Vm)];
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo(
            (WorkPhases.Gone, $"There is no server for machine {Assignments.Machine}, and its store key, {Secret}, is deleted.", (string?)null));
        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(this.cloud.Calls).IsEquivalentTo(
            [nameof(IAzureCloud.FindAsync), nameof(IAzureCloud.FindVaultAsync), nameof(IAzureCloud.RevokeSecretAsync), "Keys.DeleteAsync"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RemovingAHarnessWithNothingLeftIsDone()
    {
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(work.Reports.Single()).IsEqualTo((WorkPhases.Gone, $"There is no server for machine {Assignments.Machine}.", (string?)null));
    }

    // Removing a VM that #31 granted takes the grant (feature 0010 R23), whatever its custody and keep_data
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RemovingAHarnessDeletesItsKeyAndItsGrants(bool keepData)
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.keys.Keys.Add(Assignments.Harness);
        this.cloud.Grants[Secret] = [FakeAzureCloud.PrincipalOf(Vm)];

        await this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData)), CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted).IsEquivalentTo([Assignments.Harness]);
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(this.Scripts().Last()).IsEqualTo(keepData ? "uninstall" : "purge");
    }

    // Feature 0036 R7. Scenario: A removal told to keep the key keeps it, whatever keep_data says
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARemovalToldToKeepTheKeyKeepsIt(bool keepData)
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.Gateways[(Vm, Assignments.Harness)] = new GatewayStatus("1.2.0", "systemd", true, true);
        this.keys.Keys.Add(Assignments.Harness);
        this.cloud.Grants[Secret] = [FakeAzureCloud.PrincipalOf(Vm)];
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, keepData: keepData, custody: WorkAssignment.SupervisorCustody, keepKey: true));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEquivalentTo([Assignments.Harness]);
        await Assert.That(this.cloud.Calls).DoesNotContain("Keys.DeleteAsync");
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(work.Reports[^1].Message).IsEqualTo($"Harness {Assignments.Harness}'s gateway is removed from {Vm}, and its store key, {Secret}, is kept.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness deletes the key it read
    [Test]
    public async Task RemovingARestoredHarnessDeletesTheKeyItRead()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Keys.Add(Archived);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.keys.Deleted).IsEquivalentTo([Archived]);
        await Assert.That(work.Reports[^1].Message).EndsWith($", and its store key, harness-{Archived}, is deleted.");
    }

    // Feature 0036 R7. Scenario: Removing a restored harness whose key is still needed
    [Test]
    public async Task RemovingARestoredHarnessWhoseKeyIsNeededKeepsIt()
    {
        this.keys.Keys.Add(Archived);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Remove, custody: WorkAssignment.SupervisorCustody, keyOf: Archived, keepKey: true));

        await this.Provider().RemoveAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Keys).IsEquivalentTo([Archived]);
        await Assert.That(work.Reports.Single().Message).IsEqualTo($"There is no server for machine {Assignments.Machine}, and its store key, harness-{Archived}, is kept.");
    }

    [Test]
    public async Task AVaultTheIdentityCannotFindFailsTheRemovalNamingReader()
    {
        this.cloud.VaultId = null;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().RemoveAsync(new FakeWork(Assignments.Of(WorkAssignment.Remove)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains($"The vault {FakeHarnessKeys.VaultName} is not one of subscription");
        await Assert.That(failed.Message).Contains("Reader");
    }

    // Feature 0010 R23. Scenario: An azure supervisor-custody deploy seals the key and grants nothing
    [Test]
    public async Task ASupervisorHeldKeyIsMadeAndSealedToTheVm()
    {
        this.cloud.Add(Assignments.Machine);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Made]);
        await Assert.That(this.cloud.Grants).IsEmpty();
        await Assert.That(this.cloud.Calls).DoesNotContain(nameof(IAzureCloud.FindVaultAsync));
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Keeping harness {Assignments.Harness}'s store key in {FakeHarnessKeys.VaultName}.")).IsTrue();

        // install-key, then install with the connection key on standard input and the store key sealed to the VM
        var launched = this.cloud.Runs.Where(run => run.Script == RunCommandLauncher.Script).Select(run => run.Parameters[RunCommandLauncher.ArgumentsParameter]).ToList();
        await Assert.That(launched).Contains($"install-key --harness {Assignments.Harness}");
        var install = this.cloud.Runs.Single(run => run.ProtectedParameters.Count > 0);
        await Assert.That(install.Parameters[RunCommandLauncher.ArgumentsParameter]).Contains(" --key - --store-key-sealed ");
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Harness)]).IsEqualTo(this.keys.Values[Assignments.Harness]);
        await Assert.That(this.vms.ConnectionKeys[(Vm, Assignments.Harness)]).IsEqualTo(FakeWork.Key);
        await Assert.That(this.cloud.Runs.Any(run => run.Parameters.Values.Concat(run.ProtectedParameters.Values)
            .Any(value => value.Contains(this.keys.Values[Assignments.Harness], StringComparison.Ordinal)))).IsFalse();
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).KeySource).IsEqualTo("systemd");
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Scenario: A Setup without install-key (feature 0010 R24)
    [Test]
    public async Task ASetupBeforeContract24FailsTheWorkSayingItIsTooOld()
    {
        this.cloud.Add(Assignments.Machine);
        this.vms.KnowsInstallKey = false;

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("predates launcher contract 2.4 and can't take a sealed key");
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).Installed).IsNull();
        await Assert.That(this.vms.Deleted).IsNotEmpty();
    }

    [Test]
    public async Task ACogito2HeldKeyIsNeitherMadeNorSealed()
    {
        this.cloud.Add(Assignments.Machine);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.Cogito2Custody)), CancellationToken.None);

        await Assert.That(this.cloud.Calls.Any(call => call.StartsWith("Keys.", StringComparison.Ordinal) || call is nameof(IAzureCloud.FindVaultAsync))).IsFalse();
        await Assert.That(this.cloud.Runs.Any(run => run.Parameters.Values.Any(value => value.Contains("install-key", StringComparison.Ordinal) || value.Contains("sealed", StringComparison.Ordinal)))).IsFalse();
    }

    // Scenario: A VM #31 granted keeps its grant until removed, and its kept key is sealed to it
    [Test]
    public async Task AKeptKeyIsSealedAndNoGrantChanges()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Keys.Add(Assignments.Harness);
        this.keys.Values[Assignments.Harness] = Convert.ToBase64String(new byte[32]);
        var granted = FakeAzureCloud.PrincipalOf(Vm);
        this.cloud.Grants[Secret] = [granted];

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Kept]);
        await Assert.That(this.cloud.Grants[Secret]).IsEquivalentTo([granted]);
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Harness)]).IsEqualTo(Convert.ToBase64String(new byte[32]));
    }

    // Scenario: Deploying again changes nothing, and an upgrade reads and seals no key
    [Test]
    public async Task AnUpdateOfASupervisorHeldHarnessKeepsItsKeyAndSealsNone()
    {
        this.cloud.Add(Assignments.Machine);
        var provider = this.Provider();
        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);
        this.cloud.Runs.Clear();

        await provider.DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, version: "1.3.0", custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Made, HarnessKey.Kept], CollectionOrdering.Matching);
        await Assert.That(this.keys.Read).IsEquivalentTo([Assignments.Harness]);
        var upgrade = this.cloud.Runs.Single(run => run.Parameters.GetValueOrDefault(RunCommandLauncher.ArgumentsParameter)?.StartsWith("upgrade ", StringComparison.Ordinal) == true);
        await Assert.That(upgrade.Parameters[RunCommandLauncher.ArgumentsParameter]).DoesNotContain("sealed");
        await Assert.That(this.Scripts()).DoesNotContain("install-key");
        await Assert.That(this.vms.Gateway(Vm, Assignments.Harness).Installed).IsEqualTo("1.3.0");
    }

    [Test]
    public async Task ADeletedKeyIsRecoveredNotMadeAgain()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Deleted.Add(Assignments.Harness);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Recovered]);
    }

    // Scenario: A vault that refuses the key fails the work before anything is installed
    [Test]
    public async Task AVaultThatRefusesTheKeyFailsBeforeAnythingIsInstalled()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Failure = new WorkFailedException("The vault https://cogito-vault.vault.azure.net/ refused to keep harness's store key: 403 Forbidden.");

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody)), CancellationToken.None));

        await Assert.That(failed!.Message).Contains("403");
        await Assert.That(this.Scripts()).IsEquivalentTo(["status"]);
    }

    // Feature 0036 R5, R6. Scenario: A restore reads the key it names and makes none
    [Test]
    public async Task ARestoreReadsTheKeyItNamesAndMakesNone()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Keys.Add(Archived);
        this.keys.Values[Archived] = Convert.ToBase64String(new byte[32]);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived));

        await this.Provider().DeployAsync(work, CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEmpty();
        await Assert.That(this.keys.Keys).IsEquivalentTo([Archived]);
        await Assert.That(this.keys.Read).IsEquivalentTo([Archived]);
        await Assert.That(this.vms.StoreKeys[(Vm, Assignments.Harness)]).IsEqualTo(Convert.ToBase64String(new byte[32]));
        await Assert.That(work.Reports.Any(report => report.Phase == WorkPhases.Provisioning
            && report.Message == $"Using harness {Assignments.Harness}'s store key, harness-{Archived}, in {FakeHarnessKeys.VaultName}; none is made.")).IsTrue();
        await Assert.That(work.Reports[^1].Phase).IsEqualTo(WorkPhases.Started);
    }

    // Feature 0036 R5. Scenarios: A restore whose key is absent, or deleted, fails before anything is installed
    [Test]
    [Arguments(false, "is not in the vault")]
    [Arguments(true, "is deleted from the vault")]
    public async Task ARestoreWhoseKeyIsNotThereFailsBeforeAnythingIsInstalled(bool deleted, string why)
    {
        this.cloud.Add(Assignments.Machine);
        if (deleted)
        {
            this.keys.Deleted.Add(Archived);
        }

        var failed = await Assert.ThrowsAsync<WorkFailedException>(() =>
            this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Archived)), CancellationToken.None));

        await Assert.That(failed!.Message).IsEqualTo($"Harness {Assignments.Harness}'s store key, harness-{Archived}, {why}.");
        await Assert.That(this.keys.Keys).IsEmpty();
        await Assert.That(this.Scripts()).IsEquivalentTo(["status"]);
    }

    // Feature 0036 R3. Scenario: key_of naming the harness itself is its own key
    [Test]
    public async Task KeyOfNamingTheHarnessItselfKeepsRecoversOrMakesItsKey()
    {
        this.cloud.Add(Assignments.Machine);
        this.keys.Deleted.Add(Assignments.Harness);

        await this.Provider().DeployAsync(new FakeWork(Assignments.Of(WorkAssignment.Deploy, custody: WorkAssignment.SupervisorCustody, keyOf: Assignments.Harness)), CancellationToken.None);

        await Assert.That(this.keys.Ensured).IsEquivalentTo([HarnessKey.Recovered]);
        await Assert.That(this.cloud.Calls).DoesNotContain("Keys.RequireAsync");
    }
}
