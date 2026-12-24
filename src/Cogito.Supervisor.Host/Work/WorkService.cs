using System.Collections.Concurrent;
using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Logs;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Host.Work;

/// <summary>
/// The supervisor's work (ADR-0300, ADR-0305): it holds its signed event stream, reads its assignments on <c>ready</c>
/// and on each <c>work</c>, carries out each assignment it is not already carrying out through its provider (several at
/// once, as assigned), and reports the end: done when the provider's action returned, failed with why when it did not.
/// It acts on nothing it was not assigned, and decides nothing: an assignment it loses (<c>409</c>) it stops acting on.
/// A stream that ends is opened again at once, and one that fails after a backoff. Its <c>preflight</c>, and an action
/// reported failed, ask <see cref="PreflightSignal"/> for a preflight (ADR-0329). While the platform refuses the supervisor
/// and it waits (<see cref="IRefusalState"/>, ADR-0333) it holds no stream and takes no work, and carries on once it is
/// accepted again. An action that ends, done or failed, asks <see cref="MachineReadSignal"/> to read its machine again
/// (feature 0029, ADR-0043). It takes machine work beside harness work (ADR-0044), keyed apart (<c>machine:&lt;key&gt;</c>,
/// <c>harness:&lt;id&gt;</c>) under the same rules, through the provider's <see cref="IMachineProvider"/>: a
/// <c>configure</c> or <c>update</c> that returned has its machine read and reported, then ends done; a <c>reboot</c> that
/// returned has its machine read and reported and sends no done, since the platform ends it once the machine is back, and
/// is not taken again at its epoch. With a provider that has no machines, each piece of machine work fails at once. Since
/// protocol <c>1.12</c> (feature 0061, ADR-0075, ADR-0076) it keeps the machines its latest read of its work holds
/// (<see cref="HeldMachines"/>), and every piece of work, a harness's or a machine's, names its machine: one not held, or
/// held at a location the supervisor doesn't declare, fails before the provider sees it; otherwise the provider is given
/// the machine and the environment its location names. A machine-bound provider's machine is never provisioned, started,
/// stopped or deprovisioned: that work fails here (R7). Machine work that leaves its machine gone or stopped doesn't have
/// it read.
/// </summary>
public sealed class WorkService(
    ConnectionClient client,
    IHarnessProvider provider,
    IOptions<ConnectionOptions> options,
    TimeProvider clock,
    ILogger<WorkService> logger,
    PreflightSignal? preflight = null,
    IRefusalState? refusals = null,
    MachineReadSignal? machines = null,
    CatalogueSource? catalogue = null,
    HeldMachines? held = null,
    StepSecrets? secrets = null,
    LogSignal? logs = null) : BackgroundService
{
    // the machines the platform has the supervisor hold, from its latest read of its work (feature 0061 R3, ADR-0076)
    private readonly HeldMachines held = held ?? new HeldMachines();

    /// <summary>How long machine work waits for its machine to be read and reported before it goes on without.</summary>
    internal static readonly TimeSpan MachineReadLimit = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    // what is being carried out, by key (harness:<id>, machine:<key>): an assignment arriving again while its work runs is
    // the same work
    private readonly ConcurrentDictionary<string, Task> running = new(StringComparer.Ordinal);

    // the epoch of an assignment seen while an earlier one's work for the same key was still under way
    private readonly ConcurrentDictionary<string, int> newer = new(StringComparer.Ordinal);

    // the epoch of each machine's reboot carried out, which stays live until the platform sees the machine back: it is not
    // carried out again
    private readonly ConcurrentDictionary<string, int> rebooted = new(StringComparer.Ordinal);

    // each attempt's step sender, which may outlive its attempt by its drain (feature 0087, ADR-0093): kept apart from what
    // is running, so that taking the next attempt of the same key isn't held by it
    private readonly ConcurrentDictionary<Task, bool> draining = new();

    private readonly SemaphoreSlim taking = new(1, 1);

    /// <summary>The work under way, for the tests and for a graceful stop.</summary>
    internal IReadOnlyCollection<Task> Running => [.. this.running.Values];

    // the attempts' step senders still sending, for the tests and for a graceful stop
    internal IReadOnlyCollection<Task> Draining => [.. this.draining.Keys];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = options.Value.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            logger.LogError("No NodeId configured; the supervisor cannot be given work.");
            return;
        }

        logger.LogInformation("Supervisor {NodeId} takes work with the {Provider} provider.", nodeId, provider.Kind);

        var backoff = InitialBackoff;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // a supervisor the platform refuses, waiting to be let back in, takes no work (ADR-0333)
                if (refusals is not null)
                {
                    await refusals.WaitUntilAcceptedAsync(stoppingToken);
                }

                if (await this.ListenAsync(nodeId, stoppingToken))
                {
                    backoff = InitialBackoff;
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                logger.LogWarning("Supervisor {NodeId}'s stream for work failed: {Reason}", nodeId, exception.Message);
            }

            try
            {
                await Task.Delay(backoff, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
        }

        // what is under way finishes its step, or is cut short by the stop, and its assignment lapses (ADR-0295)
        await Task.WhenAll(this.running.Values.Select(work => work.ContinueWith(_ => { }, TaskScheduler.Default)));

        // and each attempt's steps still queued are counted as lost
        await Task.WhenAll(this.draining.Keys.Select(sender => sender.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    // Opens the attempt's step scope, current for the rest of the attempt's flow, and starts its sender beside the work
    // (feature 0087 R2, ADR-0092, ADR-0093).
    private StepScope OpenSteps(string nodeId, string work, string subject, int epoch, CancellationToken cancellationToken)
    {
        var scope = StepScope.Open(work, subject, epoch, secrets?.Values ?? [], clock);
        var sender = Task.Run(() => StepSender.RunAsync(client, nodeId, scope, logger, clock, cancellationToken), CancellationToken.None);
        this.draining[sender] = true;
        _ = sender.ContinueWith(ended => this.draining.TryRemove(ended, out _), TaskScheduler.Default);
        return scope;
    }

    /// <summary>Holds the stream until it ends, and answers whether it was opened.</summary>
    private async Task<bool> ListenAsync(string nodeId, CancellationToken cancellationToken)
    {
        using var response = await client.OpenEventsAsync(nodeId, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // not yet enrolled (409), or disabled (403), which the heartbeat acts on: ask again after the backoff
            logger.LogDebug("Supervisor {NodeId}'s stream for work was answered {Status}.", nodeId, (int)response.StatusCode);
            return false;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var name in EventStream.ReadAsync(stream, cancellationToken))
        {
            if (refusals?.Current is not null)
            {
                // refused since the stream opened: let it go, and wait to be let back in
                return true;
            }

            if (name is EventStream.Ready or EventStream.Work)
            {
                if (name == EventStream.Ready)
                {
                    // asks for logs made while it held no stream are taken too (feature 0088 R3)
                    logs?.Request();
                }

                await this.TakeAsync(nodeId, cancellationToken);
            }
            else if (name == EventStream.Logs)
            {
                // logs were asked of it: taken and answered outside work (feature 0088, ADR-0098)
                logs?.Request();
            }
            else if (name == EventStream.Preflight)
            {
                // an owner asked it to check itself (ADR-0329)
                preflight?.Request();
            }
        }

        return true;
    }

    /// <summary>Reads the assignments and the machine work, and starts each that is not under way.</summary>
    internal async Task TakeAsync(string nodeId, CancellationToken cancellationToken)
    {
        if (await client.GetWorkAsync(nodeId, cancellationToken) is not { } work)
        {
            logger.LogWarning("Supervisor {NodeId}'s work could not be read; it is read again at the next event.", nodeId);
            return;
        }

        // only the stream's loop and the end of a piece of work take work, one at a time
        await this.taking.WaitAsync(cancellationToken);
        try
        {
            // the machines it holds first: every piece of work names one of them (R3, R4)
            this.held.Set(work.Held);

            foreach (var assignment in work.Assignments ?? [])
            {
                this.Start(KeyOf(assignment), assignment.Epoch, () => this.CarryOutAsync(nodeId, assignment, cancellationToken), nodeId, cancellationToken);
            }

            foreach (var assignment in work.Machines ?? [])
            {
                var key = KeyOf(assignment);
                if (assignment.Action == MachineAssignment.Reboot && this.rebooted.TryGetValue(key, out var epoch) && assignment.Epoch <= epoch)
                {
                    // rebooted already: the platform ends it once the machine is back
                    continue;
                }

                this.Start(key, assignment.Epoch, () => this.CarryOutAsync(nodeId, assignment, cancellationToken), nodeId, cancellationToken);
            }
        }
        finally
        {
            this.taking.Release();
        }
    }

    private static string KeyOf(WorkAssignment assignment) => $"harness:{assignment.Harness}";

    private static string KeyOf(MachineAssignment assignment) =>
        $"machine:{(Guid.TryParse(assignment.Machine, out var id) ? id.ToString("N") : assignment.Machine)}";

    /// <summary>
    /// The machine a piece of work names, as held, and the declared environment its location names (R4): one not held, or
    /// held at a location the supervisor doesn't declare, fails the work before the provider sees it.
    /// </summary>
    private async Task<(Machine Machine, ConfiguredEnvironment? Environment)> ResolveAsync(string named, CancellationToken cancellationToken)
    {
        var holding = this.held.Find(named) ?? throw new WorkFailedException($"Machine {named} is not one this supervisor holds.");
        var machine = Machine.Of(holding.Machine, holding.Location);
        if (catalogue is null)
        {
            return (machine, null);
        }

        var environment = await catalogue.EnvironmentAtAsync(holding.Location, cancellationToken)
            ?? throw new WorkFailedException(
                $"Machine {machine.Id} is held at the location {holding.Location}, which is not one of this supervisor's environments.");
        return (machine, environment);
    }

    /// <summary>Starts a piece of work unless the same key's is under way, whose newer epoch is then remembered.</summary>
    private void Start(string key, int epoch, Func<Task> carryOut, string nodeId, CancellationToken cancellationToken)
    {
        if (this.running.ContainsKey(key))
        {
            // assigned again while the work of an earlier assignment runs: that work will be refused at its next report,
            // and the work is read again once it ends, so the newer is not lost
            this.newer[key] = epoch;
            return;
        }

        var work = Task.Run(carryOut, CancellationToken.None);
        this.running[key] = work;
        _ = work.ContinueWith(_ => this.EndedAsync(nodeId, key, epoch, work, cancellationToken), TaskScheduler.Default).Unwrap();
    }

    /// <summary>A piece of work ended: it is no longer under way, and a newer assignment seen meanwhile is taken.</summary>
    private async Task EndedAsync(string nodeId, string key, int ended, Task work, CancellationToken cancellationToken)
    {
        this.running.TryRemove(new KeyValuePair<string, Task>(key, work));

        if (this.newer.TryRemove(key, out var epoch) && epoch > ended && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                await this.TakeAsync(nodeId, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                // the next event on the stream reads the work again
                logger.LogDebug(exception, "The work was not read again after {Key}'s ended.", key);
            }
        }
    }

    private async Task CarryOutAsync(string nodeId, WorkAssignment assignment, CancellationToken cancellationToken)
    {
        var reporter = new WorkReporter(client, nodeId, assignment);
        using var steps = this.OpenSteps(nodeId, StepScope.HarnessWork, assignment.Harness, assignment.Epoch, cancellationToken);
        logger.LogInformation(
            "Carrying out {Action} of harness {Harness} on machine {Machine} at epoch {Epoch} (generation {Generation}, {Run}).",
            assignment.Action,
            assignment.Harness,
            assignment.Machine,
            assignment.Epoch,
            assignment.Target?.Generation,
            assignment.Target?.Run);

        string outcome;
        string? message = null;
        Machine? machine = null;
        try
        {
            // the machine it names, as held, and the environment its location names, of those the supervisor declares
            // (R4, ADR-0064, ADR-0076): one not held, or at a location it doesn't declare, fails before the provider sees it
            (machine, reporter.Environment) = await this.ResolveAsync(assignment.Machine, cancellationToken);
            reporter.Machine = machine;

            await this.ActAsync(reporter, cancellationToken);
            outcome = "done";
        }
        catch (AssignmentLostException lost)
        {
            logger.LogWarning("Stopped acting on harness {Harness}: {Reason}", assignment.Harness, lost.Message);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (WorkFailedException failed)
        {
            outcome = "failed";
            message = failed.Message;
        }
        catch (Exception exception)
        {
            // whatever the provider met, the attempt failed: the platform backs off and tries again (ADR-0295)
            logger.LogWarning(exception, "{Action} of harness {Harness} failed.", assignment.Action, assignment.Harness);
            outcome = "failed";
            message = exception.Message;
        }

        var ended = await reporter.EndAsync(outcome, message, cancellationToken);

        // the attempt has ended: its sender sends what is still queued, after the ending report (ADR-0093)
        steps.Dispose();

        // the action changed its machine, or tried to: it is read and reported again (R3, ADR-0043)
        if (machine is not null)
        {
            machines?.Request(machine);
        }

        // a failed action may be the supervisor's own want, which its next preflight says (ADR-0329)
        if (outcome == "failed")
        {
            preflight?.Request();
        }

        logger.Log(
            outcome == "done" ? LogLevel.Information : LogLevel.Warning,
            "{Action} of harness {Harness} on machine {Machine} at epoch {Epoch}: {Outcome}{Message} (the platform {Ended}).",
            assignment.Action,
            assignment.Harness,
            assignment.Machine,
            assignment.Epoch,
            outcome,
            message is null ? string.Empty : $", {message}",
            ended == ReportOutcome.Taken ? "took it" : $"answered {ended}");
    }

    private async Task CarryOutAsync(string nodeId, MachineAssignment assignment, CancellationToken cancellationToken)
    {
        var reporter = new MachineWorkReporter(client, nodeId, assignment);
        using var steps = this.OpenSteps(nodeId, StepScope.MachineWork, assignment.Machine, assignment.Epoch, cancellationToken);
        logger.LogInformation(
            "Carrying out {Action} of machine {Machine} at epoch {Epoch}{Detail}.",
            assignment.Action,
            assignment.Machine,
            assignment.Epoch,
            assignment.Action switch
            {
                MachineAssignment.Maintain => $" (maintenance {assignment.Maintenance})",
                MachineAssignment.Provision => $" (size {assignment.Size}, version {assignment.Version})",
                _ => string.Empty,
            });

        string outcome;
        string? message = null;
        Machine? machine = null;
        try
        {
            // the machine it names, as held, in the environment its location names (R4): one not held fails before the
            // provider sees it
            (machine, reporter.Environment) = await this.ResolveAsync(assignment.Machine, cancellationToken);
            reporter.Machine = machine;

            await this.ActAsync(reporter, cancellationToken);
            outcome = "done";
        }
        catch (AssignmentLostException lost)
        {
            logger.LogWarning("Stopped acting on machine {Machine}: {Reason}", assignment.Machine, lost.Message);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (WorkFailedException failed)
        {
            outcome = "failed";
            message = failed.Message;
        }
        catch (Exception exception)
        {
            // whatever the provider met, the attempt failed: the platform decides what follows
            logger.LogWarning(exception, "{Action} of machine {Machine} failed.", assignment.Action, assignment.Machine);
            outcome = "failed";
            message = exception.Message;
        }

        if (outcome == "done" && assignment.Action == MachineAssignment.Reboot)
        {
            // no done: the platform ends a reboot once the machine reports a later boot and its harnesses beat again (R11)
            this.rebooted[KeyOf(assignment)] = assignment.Epoch;
            await this.ReadAsync(machine!, cancellationToken);
            logger.LogInformation(
                "{Action} of machine {Machine} at epoch {Epoch}: rebooting (the platform ends it once the machine is back).",
                assignment.Action,
                assignment.Machine,
                assignment.Epoch);
            return;
        }

        if (outcome == "done" && assignment.Action is not (MachineAssignment.Stop or MachineAssignment.Deprovision))
        {
            // the machine as the work left it, reported before the work ends (R6), unless it is stopped or gone
            await this.ReadAsync(machine!, cancellationToken);
        }

        var ended = await reporter.EndAsync(outcome, message, cancellationToken);
        steps.Dispose();

        if (outcome == "failed")
        {
            // the work may have changed its machine, or tried to: it is read again, and the supervisor checks itself
            if (machine is not null)
            {
                _ = machines?.ReadAsync(machine, CancellationToken.None);
            }

            preflight?.Request();
        }

        logger.Log(
            outcome == "done" ? LogLevel.Information : LogLevel.Warning,
            "{Action} of machine {Machine} at epoch {Epoch}: {Outcome}{Message} (the platform {Ended}).",
            assignment.Action,
            assignment.Machine,
            assignment.Epoch,
            outcome,
            message is null ? string.Empty : $", {message}",
            ended == ReportOutcome.Taken ? "took it" : $"answered {ended}");
    }

    /// <summary>Has the machine read and reported, waiting for it up to <see cref="MachineReadLimit"/>.</summary>
    private async Task ReadAsync(Machine machine, CancellationToken cancellationToken)
    {
        if (machines is null)
        {
            return;
        }

        try
        {
            await machines.ReadAsync(machine, cancellationToken).WaitAsync(MachineReadLimit, clock, cancellationToken);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Machine {Machine} was not read within {Limit}: the work goes on without its report.", machine, MachineReadLimit);
        }
    }

    private Task ActAsync(IMachineWorkReporter work, CancellationToken cancellationToken)
    {
        if (provider is not IMachineProvider machine)
        {
            // a provider without machines takes no machine work (R9)
            return Task.FromException(new WorkFailedException(
                $"This supervisor's provider, {provider.Kind}, has no machines: it can't {work.Assignment.Action} {work.Assignment.Named}."));
        }

        // a machine-bound provider's machine is its own host, there from the claim: never provisioned, started, stopped or
        // deprovisioned (R7, ADR-0075)
        if (client.Connector.MachineBound && LifecycleVerb(work.Assignment.Action) is { } verb)
        {
            return Task.FromException(new WorkFailedException($"{provider.Kind}'s machine is the supervisor's own host: it is never {verb}."));
        }

        return work.Assignment.Action switch
        {
            MachineAssignment.Provision => machine.ProvisionAsync(work, cancellationToken),
            MachineAssignment.Start => machine.StartAsync(work, cancellationToken),
            MachineAssignment.Stop => machine.StopAsync(work, cancellationToken),
            MachineAssignment.Deprovision => machine.DeprovisionAsync(work, cancellationToken),
            MachineAssignment.Maintain => machine.MaintainAsync(work, cancellationToken),
            MachineAssignment.Update => machine.UpdateAsync(work, cancellationToken),
            MachineAssignment.Reboot => machine.RebootAsync(work, cancellationToken),

            // an action this supervisor does not know is a protocol it is behind
            _ => throw new WorkFailedException($"This supervisor does not know the machine action '{work.Assignment.Action}'."),
        };
    }

    // What a lifecycle action does to a machine, as a refusal names it; none for the machine's upkeep.
    private static string? LifecycleVerb(string action) =>
        action switch
        {
            MachineAssignment.Provision => "provisioned",
            MachineAssignment.Start => "started by the platform",
            MachineAssignment.Stop => "stopped by the platform",
            MachineAssignment.Deprovision => "deprovisioned",
            _ => null,
        };

    // Why an assignment's key_of is refused (feature 0036 R2): not 32 hexadecimal digits, or under a custody other than
    // supervisor; null when it is absent or may be acted on.
    private static string? KeyOfRefusal(WorkAssignment assignment)
    {
        if (assignment.KeyOf is not { } keyOf)
        {
            return null;
        }

        if (!Guid.TryParseExact(keyOf, "N", out _))
        {
            return $"The key_of '{keyOf}' is not a harness id; nothing was done.";
        }

        return assignment.Custody == WorkAssignment.SupervisorCustody
            ? null
            : $"Harness {assignment.Harness}'s key_of names a key its supervisor holds, but its custody is {assignment.Custody ?? WorkAssignment.Cogito2Custody}; nothing was done.";
    }

    private Task ActAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        // who holds the harness's store key (feature 0031 R2, ADR-0047): a supervisor that holds no keys can't hold its,
        // and a custody it doesn't know is a protocol it is behind; either fails before the provider sees it
        switch (work.Assignment.Custody)
        {
            case null or WorkAssignment.Cogito2Custody:
                break;
            case WorkAssignment.SupervisorCustody when client.Connector.HoldsKeys:
                break;
            case WorkAssignment.SupervisorCustody:
                return Task.FromException(new WorkFailedException(
                    $"This supervisor's provider, {provider.Kind}, holds no keys: it can't hold harness {work.Assignment.Harness}'s."));
            default:
                return Task.FromException(new WorkFailedException($"This supervisor does not know the custody '{work.Assignment.Custody}'."));
        }

        // whose key the harness reads (feature 0036 R2, ADR-0059): a harness id, and only for a key its supervisor holds,
        // since a removal deletes it; checked before the provider sees it, so nothing is done
        if (KeyOfRefusal(work.Assignment) is { } refusal)
        {
            return Task.FromException(new WorkFailedException(refusal));
        }

        return work.Assignment.Action switch
        {
            WorkAssignment.Deploy => provider.DeployAsync(work, cancellationToken),
            WorkAssignment.Update => provider.UpdateAsync(work, cancellationToken),
            WorkAssignment.Restart => provider.RestartAsync(work, cancellationToken),
            WorkAssignment.Stop => provider.StopAsync(work, cancellationToken),
            WorkAssignment.Start => provider.StartAsync(work, cancellationToken),
            WorkAssignment.Remove => provider.RemoveAsync(work, cancellationToken),

            // an action this supervisor does not know is a protocol it is behind (ADR-0304, #175)
            _ => throw new WorkFailedException($"This supervisor does not know the action '{work.Assignment.Action}'."),
        };
    }
}
