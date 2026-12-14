using System.Net;
using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Work;

/// <summary>
/// The supervisor's work loop (R12, ADR-0300, ADR-0305) against a fake platform: it reads its work on <c>ready</c> and
/// <c>work</c>, carries out each assignment through its provider, and reports how it ended; a lost assignment is acted
/// on no further. It takes machine work beside it (feature 0029, R9 to R11, ADR-0044): each action, its machine read and
/// reported before it ends, a reboot that sends no done, a failure, a provider without machines, a lost assignment and a
/// newer epoch; and each names its machine, held (feature 0061, ADR-0076): one not held fails before the provider sees it.
/// A machine-bound supervisor fails a provision, start, stop or deprovision.
/// </summary>
public sealed class WorkServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private const string DefaultMachine = FakePlatform.DefaultMachine;

    // the machine work names unless it names another, as the fake platform holds it
    private static readonly Machine Held = Machine.Of(FakePlatform.DefaultMachine, FakePlatform.DefaultLocation);

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;
    private WorkService? service;

    public WorkServiceTests()
    {
        this.client = this.ClientAs(Connector.Supervisor);
    }

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            this.platform.EndStreams();
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
    }

    [Test]
    public async Task WorkAssignedWhileListeningIsCarriedOutAndReportedDone()
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider);

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(WorkPhases.Started);
        await Assert.That(end.GetProperty("reference").GetString()).IsEqualTo("process:42");
        await Assert.That(end.GetProperty("epoch").GetInt32()).IsEqualTo(1);
    }

    // Feature 0048, F5 (ADR-0064); feature 0061 R4: work names its machine, held at a location; the provider is given the
    // environment that location names, and work on a machine held at a location the supervisor does not declare fails before
    // its provider sees it
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WorkIsGivenTheEnvironmentItsMachinesLocationNames(bool declared)
    {
        var provider = new RecordingProvider();
        var westeurope = new ConfiguredEnvironment("westeurope", null, null, []);
        var catalogue = new CatalogueSource(provider, new CatalogueOptions([westeurope]));
        await this.StartAsync(provider, catalogue: catalogue);

        var harness = Guid.NewGuid().ToString("N");
        var machine = Guid.NewGuid().ToString("N");
        var location = declared ? Locations.OfScope("fake", "westeurope") : Locations.OfScope("fake", "northeurope");
        this.platform.Hold(machine, location);
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Machine: machine));

        var end = await this.EndOfAsync(harness);
        if (declared)
        {
            await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
            await Assert.That(provider.Environments).IsEquivalentTo(new ConfiguredEnvironment?[] { westeurope });
        }
        else
        {
            await Assert.That(provider.Actions).IsEmpty();
            await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
            await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"Machine {machine} is held at the location {location}, which is not one of this supervisor's environments.");
        }
    }

    // Feature 0031 R2: a supervisor that holds no keys can't hold a harness's, and fails it before its provider sees it
    [Test]
    public async Task SupervisorCustodyIsRefusedBeforeActingByASupervisorThatHoldsNoKeys()
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider);

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Custody: WorkAssignment.SupervisorCustody));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEmpty();
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"This supervisor's provider, {provider.Kind}, holds no keys: it can't hold harness {harness}'s.");
    }

    [Test]
    public async Task SupervisorCustodyIsCarriedOutByASupervisorThatHoldsKeys()
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "azure", HoldsKeys = true }));

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Custody: WorkAssignment.SupervisorCustody));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
    }

    // Scenario: An unknown custody is refused; cogito2 named is as none
    [Test]
    [Arguments("owner", false)]
    [Arguments("cogito2", true)]
    public async Task ACustodyItDoesNotKnowIsRefusedAndCogito2IsAsNone(string custody, bool carriedOut)
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "azure", HoldsKeys = true }));

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Custody: custody));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions.Count).IsEqualTo(carriedOut ? 1 : 0);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo(carriedOut ? "done" : "failed");
        if (!carriedOut)
        {
            await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"This supervisor does not know the custody '{custody}'.");
        }
    }

    // Feature 0036 R2. Scenario: key_of under cogito2 custody is refused, before the provider sees it
    [Test]
    [Arguments(null)]
    [Arguments(WorkAssignment.Cogito2Custody)]
    public async Task KeyOfOutsideSupervisorCustodyIsRefusedBeforeActing(string? custody)
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "azure", HoldsKeys = true }));

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Remove, Custody: custody, KeyOf: Guid.NewGuid().ToString("N")));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEmpty();
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString())
            .IsEqualTo($"Harness {harness}'s key_of names a key its supervisor holds, but its custody is cogito2; nothing was done.");
    }

    // Feature 0036 R2. Scenario: A malformed key_of is refused
    [Test]
    [Arguments("harness-x")]
    [Arguments("a1b2c3d4-e5f6-4a5b-9c8d-7e6f5a4b3c2d")]
    public async Task AKeyOfThatIsNotAHarnessIdIsRefusedBeforeActing(string keyOf)
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "azure", HoldsKeys = true }));

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Custody: WorkAssignment.SupervisorCustody, KeyOf: keyOf));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEmpty();
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"The key_of '{keyOf}' is not a harness id; nothing was done.");
    }

    // Feature 0036 R2: key_of under supervisor custody, and keep_key under any, reach the provider
    [Test]
    public async Task KeyOfUnderSupervisorCustodyAndKeepKeyAreCarriedOut()
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "azure", HoldsKeys = true }));

        var restored = Guid.NewGuid().ToString("N");
        var cogito2 = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(restored, 1, WorkAssignment.Deploy, Custody: WorkAssignment.SupervisorCustody, KeyOf: Guid.NewGuid().ToString("N")));
        this.platform.Assign(new FakeAssignment(cogito2, 1, WorkAssignment.Remove, KeepKey: true));

        await Assert.That((await this.EndOfAsync(restored)).GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That((await this.EndOfAsync(cogito2)).GetProperty("outcome").GetString()).IsEqualTo("done");
    }

    [Test]
    public async Task WorkWaitingWhenTheStreamOpensIsReadOnReady()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 2, WorkAssignment.Stop, Run: "stopped"));
        var provider = new RecordingProvider();

        await this.StartAsync(provider);

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Stop, harness)]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
    }

    [Test]
    public async Task AFailedActionIsReportedFailedWithWhy()
    {
        await this.StartAsync(new FailingProvider());

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var end = await this.EndOfAsync(harness);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(WorkPhases.Failed);
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo(FailingProvider.Why);
    }

    [Test]
    public async Task ALostAssignmentIsActedOnNoFurther()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.WorkRefusal = refused => refused == harness ? FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType) : null;
        var provider = new RecordingProvider();
        await this.StartAsync(provider);

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        await WaitUntilAsync(() => provider.Lost == 1);

        // the first report was refused: the provider stopped there, and nothing ended the assignment; a stop waits for
        // the work under way, so once stopped there is nothing more to come
        await this.StopAsync();
        await Assert.That(provider.Reached).IsEqualTo(0);
        await Assert.That(this.platform.Reports.Count(report => report.Harness == harness)).IsEqualTo(1);
        await Assert.That(this.platform.Reports.Any(report => report.Report.TryGetProperty("outcome", out _))).IsFalse();
    }

    [Test]
    public async Task TheStreamsPreflightAsksForOne()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new RecordingProvider(), signal);

        this.platform.AskForPreflight();

        await Assert.That(await signal.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None)).IsTrue();
    }

    [Test]
    public async Task ADoneActionAsksForNone()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new RecordingProvider(), signal);
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await this.EndOfAsync(harness);

        // the end is reported before a failure asks for a preflight: once stopped, the work has run its course
        await this.StopAsync();
        await Assert.That(await signal.WaitAsync(TimeSpan.Zero, TimeProvider.System, CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task AFailedActionAsksForOne()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new FailingProvider(), signal);
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await this.EndOfAsync(harness);

        await Assert.That(await signal.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None)).IsTrue();
    }

    // Feature 0029, R6: an action that ends, done or failed, asks for its harness's machine to be read again.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnActionThatEndsAsksForItsMachineToBeRead(bool fails)
    {
        var machines = new MachineReadSignal();
        await this.StartAsync(fails ? new FailingProvider() : new RecordingProvider(), machines: machines);
        var harness = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var asked = await machines.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None);
        await Assert.That(asked).IsEquivalentTo([new MachineRead(Held)]);
        await Assert.That(this.platform.Reports.Any(report => report.Harness == harness && report.Report.TryGetProperty("outcome", out _))).IsTrue();
    }

    [Test]
    public async Task ALostAssignmentAsksForNoRead()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.WorkRefusal = refused => refused == harness ? FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType) : null;
        var machines = new MachineReadSignal();
        var provider = new RecordingProvider();
        await this.StartAsync(provider, machines: machines);

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await WaitUntilAsync(() => provider.Lost == 1);
        await this.StopAsync();

        await Assert.That(await machines.WaitAsync(TimeSpan.Zero, TimeProvider.System, CancellationToken.None)).IsNull();
    }

    // A supervisor that waits on a refusal (ADR-0333) holds no stream and takes no work, and carries on once it is accepted.
    [Test]
    public async Task ASupervisorWaitingOnARefusalTakesNoWorkUntilItIsAccepted()
    {
        var refusals = new WatchedRefusals();
        refusals.Refuse(Refusal.TenantNotEnabled);
        var provider = new RecordingProvider();
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        await this.ServeAsync(provider, refusals: refusals);

        // it waits to be let back in before it opens a stream, so once it is seen waiting it has opened none
        await WaitUntilAsync(() => refusals.Waited, "the service waiting to be let back in");
        await Assert.That(this.platform.StreamsOpened).IsEqualTo(0);
        await Assert.That(provider.Actions).IsEmpty();

        refusals.Accept();

        await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
    }

    // Scenario: Maintain
    [Test]
    public async Task MaintainReportsRunningReadsTheMachineAndEndsDone()
    {
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Maintain, "security"));

        var end = await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(provider.Work).IsEquivalentTo([(MachineAssignment.Maintain, DefaultMachine, 1, "security")]);
        await Assert.That(end.GetProperty("machine").GetString()).IsEqualTo(DefaultMachine);
        await Assert.That(end.TryGetProperty("harness", out _)).IsFalse();
        await Assert.That(end.TryGetProperty("location", out _)).IsFalse();
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(MachinePhases.Done);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(end.GetProperty("epoch").GetInt32()).IsEqualTo(1);

        // running first; then the machine read and reported, while only running had been reported; then done
        var phases = this.platform.MachineWorkReports.Select(report => report.GetProperty("phase").GetString()!).ToList();
        await Assert.That(phases).IsEquivalentTo([MachinePhases.Running, MachinePhases.Done], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(reads.Machines).IsEquivalentTo([(Held, 1)]);
    }

    // Scenario: Update
    [Test]
    public async Task UpdateOfAMachineEndsDone()
    {
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);

        // the platform writes a machine's GUID in whichever form; it is the same machine
        this.platform.AssignMachine(new FakeMachineAssignment(Guid.ParseExact(DefaultMachine, "N").ToString("D"), 2, MachineAssignment.Update));

        await WaitUntilAsync(() => this.platform.MachineWorkReports.Any(report => report.TryGetProperty("outcome", out _)), "the end of the update");
        var end = this.platform.MachineWorkReports.Single(report => report.TryGetProperty("outcome", out _));
        await Assert.That(provider.Work).IsEquivalentTo([(MachineAssignment.Update, DefaultMachine, 2, "managed")]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(reads.Machines).IsEquivalentTo([(Held, 1)]);
    }

    // Scenario: Provision, start, stop and deprovision are carried out by the provider; a machine stopped or gone isn't read
    [Test]
    [Arguments(MachineAssignment.Provision, MachinePhases.Provisioning, true)]
    [Arguments(MachineAssignment.Start, MachinePhases.Starting, true)]
    [Arguments(MachineAssignment.Stop, MachinePhases.Stopping, false)]
    [Arguments(MachineAssignment.Deprovision, MachinePhases.Removing, false)]
    public async Task ALifecycleActionIsCarriedOutByTheProvider(string action, string phase, bool read)
    {
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, action, Size: "b2s", Version: "1.4.0"));

        var end = await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(provider.Work.Single().Action).IsEqualTo(action);
        await Assert.That(this.platform.MachineWorkReports.First().GetProperty("phase").GetString()).IsEqualTo(phase);
        await Assert.That(reads.Machines.Count).IsEqualTo(read ? 1 : 0);
        if (action == MachineAssignment.Provision)
        {
            await Assert.That(provider.Provisions).IsEquivalentTo([("b2s", "1.4.0")]);
        }
    }

    // Scenario: A local supervisor is told to provision its machine
    [Test]
    [Arguments(MachineAssignment.Provision, "provisioned")]
    [Arguments(MachineAssignment.Start, "started by the platform")]
    [Arguments(MachineAssignment.Stop, "stopped by the platform")]
    [Arguments(MachineAssignment.Deprovision, "deprovisioned")]
    public async Task AMachineBoundSupervisorFailsALifecycleActionBeforeItsProviderSeesIt(string action, string verb)
    {
        var provider = new RecordingMachines();
        await this.StartAsync(provider, client: this.ClientAs(Connector.Supervisor with { Provider = "fake", MachineBound = true }));

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, action, Size: "b2s", Version: "1.4.0"));

        var end = await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"fake's machine is the supervisor's own host: it is never {verb}.");
        await Assert.That(provider.Work).IsEmpty();
    }

    // Scenario: Work naming a machine the supervisor doesn't hold
    [Test]
    public async Task MachineWorkOnAMachineNotHeldFailsBeforeTheProviderSeesIt()
    {
        this.platform.HoldsWhatWorkNames = false;
        var provider = new RecordingMachines();
        await this.StartAsync(provider);
        var stranger = Guid.NewGuid().ToString("N");

        this.platform.AssignMachine(new FakeMachineAssignment(stranger, 1, MachineAssignment.Update));

        var end = await this.EndOfMachineAsync(stranger);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"Machine {stranger} is not one this supervisor holds.");
        await Assert.That(provider.Work).IsEmpty();
    }

    [Test]
    public async Task HarnessWorkOnAMachineNotHeldFailsBeforeTheProviderSeesIt()
    {
        this.platform.HoldsWhatWorkNames = false;
        var provider = new RecordingProvider();
        await this.StartAsync(provider);
        var harness = Guid.NewGuid().ToString("N");
        var stranger = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy, Machine: stranger));

        var end = await this.EndOfAsync(harness);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"Machine {stranger} is not one this supervisor holds.");
        await Assert.That(provider.Actions).IsEmpty();
    }

    // Scenario: An update below a dependency's minimum
    [Test]
    public async Task AnUpdateThatFailsEndsFailedWithSetupsLine()
    {
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines { Failure = "Setup refused machine-update (error: podman 4.9.3 is below the 5.0 harness 1.4.0 needs.): …" };
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Update));

        var end = await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(MachinePhases.Failed);
        await Assert.That(end.GetProperty("message").GetString()).Contains("podman");

        // the machine is read again all the same, once the work has ended
        await WaitUntilAsync(() => reads.Machines.Count == 1, "the machine's read");
        await Assert.That(reads.Machines.Single().Reported).IsEqualTo(2);
    }

    // Scenario: A reboot (the loop's half)
    [Test]
    public async Task ARebootReportsRebootingReadsTheMachineAndSendsNoDone()
    {
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Reboot));
        await WaitUntilAsync(() => reads.Machines.Count == 1, "the machine's read after its reboot");

        // the reboot stays live until the platform sees the machine back: more work doesn't run it again
        var other = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(other, 1, WorkAssignment.Deploy));
        await this.EndOfAsync(other);
        await this.StopAsync();

        await Assert.That(provider.Work).IsEquivalentTo([(MachineAssignment.Reboot, DefaultMachine, 1, "managed")]);
        await Assert.That(this.platform.MachineWorkReports.Select(report => report.GetProperty("phase").GetString()!)).IsEquivalentTo([MachinePhases.Rebooting]);
        await Assert.That(this.platform.MachineWorkReports.Any(report => report.TryGetProperty("outcome", out _))).IsFalse();
        await Assert.That(this.platform.MachineAssignments.ContainsKey(DefaultMachine)).IsTrue();
    }

    // Scenario: A provider without machines
    [Test]
    public async Task AProviderWithoutMachinesFailsMachineWorkAtOnce()
    {
        await this.StartAsync(new RecordingProvider());

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Maintain, "security"));

        var end = await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo($"This supervisor's provider, fake, has no machines: it can't maintain machine {DefaultMachine}.");
        await Assert.That(this.platform.MachineWorkReports.Count).IsEqualTo(1);
    }

    // Scenario: The assignment is lost
    [Test]
    public async Task LostMachineWorkIsActedOnNoFurther()
    {
        this.platform.MachineWorkRefusal = _ => FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType);
        var machines = new MachineReadSignal();
        var reads = this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Update));
        await WaitUntilAsync(() => provider.Lost == 1);
        await this.StopAsync();

        await Assert.That(provider.Reached).IsEqualTo(0);
        await Assert.That(this.platform.MachineWorkReports.Count).IsEqualTo(1);
        await Assert.That(reads.Machines).IsEmpty();
    }

    // Scenario: A newer epoch while working
    [Test]
    public async Task ANewerEpochIsTakenUpWhenTheWorkUnderWayEnds()
    {
        var machines = new MachineReadSignal();
        this.ServeReads(machines);
        var provider = new RecordingMachines { Holding = new TaskCompletionSource() };
        await this.StartAsync(provider, machines: machines);

        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 3, MachineAssignment.Update));
        await provider.Entered.Task;
        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 4, MachineAssignment.Update));

        // one piece of work at a time on the machine: epoch 4 waits for epoch 3's
        await Task.Delay(100);
        await Assert.That(provider.Work.Count).IsEqualTo(1);

        provider.Holding.SetResult();
        var end = await this.EndOfMachineAsync(DefaultMachine, epoch: 4);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(provider.Work.Select(work => work.Epoch)).IsEquivalentTo([3, 4], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Harness and machine work are keyed apart: a harness's and its machine's are both carried out. Each is asserted by
    // what was carried out, not how often (#63): the second assignment's event reads the work again, and a read made just
    // before the other's done report still lists it, so the other is taken again once it has ended, as any work still
    // listed is, which is safe to repeat.
    [Test]
    public async Task HarnessAndMachineWorkAreKeyedApart()
    {
        var machines = new MachineReadSignal();
        this.ServeReads(machines);
        var provider = new RecordingMachines();
        await this.StartAsync(provider, machines: machines);
        var harness = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        this.platform.AssignMachine(new FakeMachineAssignment(DefaultMachine, 1, MachineAssignment.Maintain, "off"));

        await this.EndOfAsync(harness);
        await this.EndOfMachineAsync(DefaultMachine);
        await Assert.That(provider.Actions.Distinct()).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
        await Assert.That(provider.Work.Select(work => (work.Action, work.Machine)).Distinct()).IsEquivalentTo([(MachineAssignment.Maintain, DefaultMachine)]);
    }

    /// <summary>The report that ended the machine's work at <paramref name="epoch"/>, or at any.</summary>
    private async Task<System.Text.Json.JsonElement> EndOfMachineAsync(string machine, int? epoch = null)
    {
        System.Text.Json.JsonElement? end = null;
        await WaitUntilAsync(() =>
        {
            end = this.platform.MachineWorkReports
                .Where(report => report.GetProperty("machine").GetString() == machine && report.TryGetProperty("outcome", out _) && (epoch is null || report.GetProperty("epoch").GetInt32() == epoch))
                .Select(report => (System.Text.Json.JsonElement?)report)
                .FirstOrDefault();
            return end is not null;
        },
        $"the end of machine {machine}'s work");

        return end!.Value;
    }

    /// <summary>Serves the signal's reads as the report service would, recording each machine with how many machine work reports had been sent.</summary>
    private Reads ServeReads(MachineReadSignal machines)
    {
        var reads = new Reads();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var asked = await machines.WaitAsync(TimeSpan.FromMinutes(10), TimeProvider.System, CancellationToken.None);
                foreach (var read in asked ?? [])
                {
                    if (read.Machine is { } machine)
                    {
                        lock (reads.Machines)
                        {
                            reads.Machines.Add((machine, this.platform.MachineWorkReports.Count));
                        }
                    }

                    read.Done?.TrySetResult();
                }
            }
        });

        return reads;
    }

    private ConnectionClient ClientAs(Connector connector)
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        return new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, connector);
    }

    private sealed class Reads
    {
        public List<(Machine Machine, int Reported)> Machines { get; } = [];
    }

    private async Task StartAsync(
        IHarnessProvider provider, PreflightSignal? signal = null, MachineReadSignal? machines = null, ConnectionClient? client = null, CatalogueSource? catalogue = null)
    {
        await this.ServeAsync(provider, signal, machines: machines, client: client, catalogue: catalogue);
        await WaitUntilAsync(() => this.platform.StreamsOpened > 0);
    }

    /// <summary>Starts the service without waiting for its stream, which a refused supervisor never opens.</summary>
    private async Task ServeAsync(
        IHarnessProvider provider,
        PreflightSignal? signal = null,
        IRefusalState? refusals = null,
        MachineReadSignal? machines = null,
        ConnectionClient? client = null,
        CatalogueSource? catalogue = null)
    {
        this.service = new WorkService(
            client ?? this.client,
            provider,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            TimeProvider.System,
            NullLogger<WorkService>.Instance,
            signal,
            refusals: refusals,
            machines: machines,
            catalogue: catalogue);

        await this.service.StartAsync(CancellationToken.None);
    }

    // Ends the stream and stops the service, which waits for the work under way.
    private async Task StopAsync()
    {
        var service = this.service!;
        this.service = null;
        this.platform.EndStreams();
        await service.StopAsync(CancellationToken.None);
        service.Dispose();
    }

    /// <summary>The report that ended the harness's assignment.</summary>
    private async Task<System.Text.Json.JsonElement> EndOfAsync(string harness)
    {
        System.Text.Json.JsonElement? end = null;
        await WaitUntilAsync(() =>
        {
            end = this.platform.Reports
                .Where(report => report.Harness == harness && report.Report.TryGetProperty("outcome", out _))
                .Select(report => (System.Text.Json.JsonElement?)report.Report)
                .FirstOrDefault();
            return end is not null;
        },
        $"the end of harness {harness}'s assignment");

        return end!.Value;
    }

    private static readonly TimeSpan Deadline = Waits.Deadline;

    private static Task WaitUntilAsync(Func<bool> condition, string what = "what the test waits for") =>
        Waits.UntilAsync(condition, what);

    // The host's refusal state, which also says when the service has come to wait on it while refused.
    private sealed class WatchedRefusals : IRefusalState
    {
        private readonly RefusalState state = new();
        private volatile bool waited;

        public bool Waited => this.waited;

        public Refusal? Current => this.state.Current;

        public string? WrongKind => this.state.WrongKind;

        public void Refuse(Refusal refusal) => this.state.Refuse(refusal);

        public void Accept() => this.state.Accept();

        public Task WaitUntilAcceptedAsync(CancellationToken cancellationToken)
        {
            var waiting = this.state.WaitUntilAcceptedAsync(cancellationToken);
            if (!waiting.IsCompleted)
            {
                this.waited = true;
            }

            return waiting;
        }
    }

    /// <summary>A provider every action of which fails, saying why.</summary>
    private sealed class FailingProvider : IHarnessProvider
    {
        public const string Why = "This machine cannot do that.";

        public string Kind => "failing";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("default", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Default")]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        private static Task Fail() => Task.FromException(new WorkFailedException(Why));
    }

    /// <summary>
    /// A provider with machines too: its harness actions as <see cref="RecordingProvider"/>'s, and its machine work reporting
    /// its phase (running, rebooting, provisioning and so on), recorded, then failing with <see cref="Failure"/> when set, or waiting for <see cref="Holding"/>.
    /// </summary>
    private sealed class RecordingMachines : IHarnessProvider, IMachineProvider
    {
        private readonly RecordingProvider harnesses = new();

        public List<(string Action, string Machine, int Epoch, string Maintenance)> Work { get; } = [];

        public List<(string Action, string Harness)> Actions => this.harnesses.Actions;

        public string? Failure { get; init; }

        public TaskCompletionSource? Holding { get; init; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Lost { get; private set; }

        public int Reached { get; private set; }

        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.DeployAsync(work, cancellationToken);

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.UpdateAsync(work, cancellationToken);

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.RestartAsync(work, cancellationToken);

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.StopAsync(work, cancellationToken);

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.StartAsync(work, cancellationToken);

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.harnesses.RemoveAsync(work, cancellationToken);

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) => this.harnesses.TypesAsync(environment, cancellationToken);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => this.harnesses.PreflightAsync(cancellationToken);

        public Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken) => Task.FromResult<MachineStatus?>(null);

        public List<(string Size, string Version)> Provisions { get; } = [];

        public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken)
        {
            this.Provisions.Add((work.Assignment.Size ?? "(none)", work.Assignment.Version ?? "(none)"));
            return this.WorkAsync(work, MachinePhases.Provisioning, cancellationToken);
        }

        public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Starting, cancellationToken);

        public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Stopping, cancellationToken);

        public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Removing, cancellationToken);

        public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Running, cancellationToken);

        public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Running, cancellationToken);

        public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => this.WorkAsync(work, MachinePhases.Rebooting, cancellationToken);

        private async Task WorkAsync(IMachineWorkReporter work, string phase, CancellationToken cancellationToken)
        {
            lock (this.Work)
            {
                this.Work.Add((work.Assignment.Action, work.Machine.Key, work.Assignment.Epoch, work.Assignment.Maintenance ?? "(none)"));
            }

            try
            {
                await work.ReportAsync(phase, "Working.", cancellationToken);
            }
            catch (AssignmentLostException)
            {
                this.Lost++;
                throw;
            }

            this.Entered.TrySetResult();
            if (this.Holding is { } holding)
            {
                await holding.Task;
            }

            if (this.Failure is { } failure)
            {
                throw new WorkFailedException(failure);
            }

            this.Reached++;
        }
    }

    /// <summary>A provider that reports started and records what it was asked to do.</summary>
    private sealed class RecordingProvider : IHarnessProvider
    {
        public List<(string Action, string Harness)> Actions { get; } = [];

        public List<ConfiguredEnvironment?> Environments { get; } = [];

        public int Lost { get; private set; }

        public int Reached { get; private set; }

        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Stopped, cancellationToken);

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Gone, cancellationToken);

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("default", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Default")]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        private async Task ActAsync(IWorkReporter work, string phase, CancellationToken cancellationToken)
        {
            lock (this.Actions)
            {
                this.Actions.Add((work.Assignment.Action, work.Assignment.Harness));
                this.Environments.Add(work.Environment);
            }

            try
            {
                await work.ReportAsync(phase, "Done here.", "process:42", cancellationToken);
            }
            catch (AssignmentLostException)
            {
                this.Lost++;
                throw;
            }

            this.Reached++;
        }
    }
}
