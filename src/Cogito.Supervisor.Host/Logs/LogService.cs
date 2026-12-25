using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Work;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Host.Logs;

// A machine's latest logs, or the supervisor's own, read when the platform asks (feature 0088, protocol 1.15, ADR-0096,
// ADR-0098; feature 0089, protocol 1.16, ADR-0100). On each signal (the stream's logs or ready) it takes what is asked; each
// ask is answered once, on a task of its own: a scope it doesn't know is unknown with nothing read; the scope supervisor
// naming no harness or machine is read from its own RecentLog, one read at a time, beside any work (else failed); ids not of the protocol's form, a machine not held or a provider that can't read
// logs are failed with nothing run; otherwise the provider's IMachineLogs reads it, one read a machine at a time and
// different machines at once, never under the machine's lock. Each entry is redacted of the supervisor's own secrets and
// of passwords in addresses and cleaned of control characters, the oldest are left out until the answer fits 256 KiB,
// and the answer is sent with its retries. A read isn't work: it takes no slot of WorkService's, reports nothing and is
// no step. A stop cancels the reads under way, unanswered, and their asks expire on the platform.
public sealed partial class LogService(
    ConnectionClient client,
    IHarnessProvider provider,
    IOptions<ConnectionOptions> options,
    LogSignal signal,
    HeldMachines held,
    TimeProvider clock,
    ILogger<LogService> logger,
    StepSecrets? secrets = null,
    RecentLog? recent = null) : BackgroundService
{
    public const string HarnessScope = "harness";

    public const string MachineScope = "machine";

    public const string SupervisorScope = "supervisor";

    // How many times an answer is sent at most while the platform can't be reached, and how long apart (ADR-0098).
    public const int Sends = 3;

    public static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(2);

    // what is being read and answered
    private readonly ConcurrentDictionary<Task, bool> answering = new();

    // one read a machine at a time
    private readonly ConcurrentDictionary<string, SemaphoreSlim> machines = new(StringComparer.Ordinal);

    // one read of its own log at a time
    private readonly SemaphoreSlim own = new(1, 1);

    // The asks under way, for the tests and for a graceful stop.
    internal IReadOnlyCollection<Task> Answering => [.. this.answering.Keys];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = options.Value.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(stoppingToken);
                await this.TakeAsync(nodeId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // what is under way is cut short by the stop, unanswered
        await Task.WhenAll(this.answering.Keys.Select(answer => answer.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    internal async Task TakeAsync(string nodeId, CancellationToken cancellationToken)
    {
        if (await client.TakeLogsAsync(nodeId, cancellationToken) is not { } asks)
        {
            logger.LogWarning("Supervisor {NodeId}'s asks for logs could not be taken; they are taken again at the next event.", nodeId);
            return;
        }

        foreach (var ask in asks)
        {
            var answer = Task.Run(() => this.AnswerAsync(nodeId, ask, cancellationToken), CancellationToken.None);
            this.answering[answer] = true;
            _ = answer.ContinueWith(ended => this.answering.TryRemove(ended, out _), TaskScheduler.Default);
        }
    }

    private async Task AnswerAsync(string nodeId, LogsAsk ask, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var logs = await this.ReadAsync(ask, cancellationToken);
        var answer = this.Prepare(ask.Id, logs);

        if (ask.Scope == SupervisorScope)
        {
            logger.LogInformation(
                "Logs {Ask} of supervisor: {Outcome} in {Duration} ms, {Count} entries.",
                ask.Id,
                answer.Outcome,
                watch.ElapsedMilliseconds,
                answer.Entries?.Count ?? 0);
            await this.SendAsync(nodeId, answer, cancellationToken);
            return;
        }

        logger.LogInformation(
            "Logs {Ask} of {Scope} {Subject} on machine {Machine}: {Outcome} in {Duration} ms, {Count} entries, {Missing} missing.",
            ask.Id,
            ask.Scope,
            ask.Harness ?? ask.Machine ?? "(none)",
            ask.Machine ?? "(none)",
            answer.Outcome,
            watch.ElapsedMilliseconds,
            answer.Entries?.Count ?? 0,
            answer.Missing?.Count ?? 0);

        await this.SendAsync(nodeId, answer, cancellationToken);
    }

    // What was asked, read: every refusal decided before anything runs (R3, R4).
    private async Task<MachineLogs> ReadAsync(LogsAsk ask, CancellationToken cancellationToken)
    {
        if (ask.Scope == SupervisorScope)
        {
            return await this.ReadOwnAsync(ask, cancellationToken);
        }

        if (ask.Scope is not (HarnessScope or MachineScope))
        {
            return new MachineLogs(LogsOutcomes.Unknown, $"This supervisor doesn't know the scope '{ask.Scope}'.", [], []);
        }

        if (!Id().IsMatch(ask.Machine ?? string.Empty)
            || (ask.Scope == HarnessScope) != (ask.Harness is not null)
            || (ask.Harness is { } harness && !Id().IsMatch(harness)))
        {
            return MachineLogs.Failed(
                $"The ask for {ask.Scope} logs names {(ask.Harness is null ? "no harness" : $"the harness '{ask.Harness}'")} and {(ask.Machine is null ? "no machine" : $"the machine '{ask.Machine}'")}, which aren't what the scope needs: nothing was read.");
        }

        if (provider is not IMachineLogs reader)
        {
            return MachineLogs.Failed("This supervisor's provider can't read a machine's logs.");
        }

        if (held.Find(ask.Machine!) is not { } holding)
        {
            return MachineLogs.Failed($"This supervisor doesn't hold machine {ask.Machine}.");
        }

        var machine = Machine.Of(holding.Machine, holding.Location);
        var reading = this.machines.GetOrAdd(machine.Id, _ => new SemaphoreSlim(1, 1));
        await reading.WaitAsync(cancellationToken);
        try
        {
            return await reader.LatestAsync(machine, ask.Harness, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // a provider that threw: the read fails, and says why
            logger.LogWarning("Reading machine {Machine}'s logs failed: {Reason}", machine.Id, exception.Message);
            return MachineLogs.Failed($"Reading machine {machine.Id}'s logs failed: {exception.Message}");
        }
        finally
        {
            reading.Release();
        }
    }

    // Its own recent log (feature 0089 R4, R5, ADR-0100): naming no harness or machine, read one at a time and never under a
    // machine's lock; a folder or file that can't be read is failed, saying why.
    private async Task<MachineLogs> ReadOwnAsync(LogsAsk ask, CancellationToken cancellationToken)
    {
        if (ask.Harness is not null || ask.Machine is not null)
        {
            return MachineLogs.Failed(
                $"The ask for the supervisor's own logs names {(ask.Harness is null ? "no harness" : $"the harness '{ask.Harness}'")} and {(ask.Machine is null ? "no machine" : $"the machine '{ask.Machine}'")}, which the scope doesn't take: nothing was read.");
        }

        if (recent is null)
        {
            return MachineLogs.Failed("This supervisor keeps no recent log.");
        }

        await this.own.WaitAsync(cancellationToken);
        try
        {
            return MachineLogs.Done(recent.Latest(RecentLog.ReadBytes), []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Reading the supervisor's own recent log failed: {Reason}", exception.Message);
            return MachineLogs.Failed($"Reading the supervisor's own recent log failed: {exception.Message}");
        }
        finally
        {
            this.own.Release();
        }
    }

    // The answer, its entries redacted and cleaned (R7), and the oldest left out until it fits.
    private LogsAnswer Prepare(string id, MachineLogs logs)
    {
        if (logs.Outcome != LogsOutcomes.Done)
        {
            return new LogsAnswer(id, logs.Outcome, logs.Message, null, null);
        }

        var known = secrets?.Values ?? [];
        var entries = logs.Entries
            .Select(entry => entry with
            {
                Text = StepOutput.Clean(StepOutput.Redact(entry.Text, known)),
                Source = entry.Source is null ? null : StepOutput.Clean(StepOutput.Redact(entry.Source, known)),
            })
            .ToList();

        return Fit(new LogsAnswer(id, LogsOutcomes.Done, null, entries, logs.Missing));
    }

    // The answer with its oldest entries left out until its body is at most 256 KiB (R7).
    internal static LogsAnswer Fit(LogsAnswer answer)
    {
        var entries = answer.Entries ?? [];
        var size = ConnectionClient.LogsBody(answer).Length;
        if (size <= ConnectionClient.MaxLogsBody)
        {
            return answer;
        }

        // each entry's share of the body, and its comma, dropped oldest first
        var drop = 0;
        while (drop < entries.Count && size > ConnectionClient.MaxLogsBody)
        {
            size -= ConnectionClient.LogEntrySize(entries[drop]) + 1;
            drop++;
        }

        var fitted = answer with { Entries = [.. entries.Skip(drop)] };
        while (fitted.Entries!.Count > 0 && ConnectionClient.LogsBody(fitted).Length > ConnectionClient.MaxLogsBody)
        {
            fitted = fitted with { Entries = [.. fitted.Entries.Skip(1)] };
        }

        return fitted;
    }

    // Sent once (R8): tried twice more, two seconds apart, while the platform can't be reached; once more with the oldest
    // half of the entries left out when too large; dropped, logged, when gone or refused.
    private async Task SendAsync(string nodeId, LogsAnswer answer, CancellationToken cancellationToken)
    {
        var shortened = false;
        for (var sent = 1; ; sent++)
        {
            var outcome = await client.SendLogsAsync(nodeId, answer, cancellationToken);
            switch (outcome)
            {
                case LogsOutcome.Held:
                    return;
                case LogsOutcome.TooLarge when !shortened && answer.Entries is { Count: > 0 } entries:
                    shortened = true;
                    answer = answer with { Entries = [.. entries.Skip(entries.Count / 2 + entries.Count % 2)] };
                    sent--;
                    continue;
                case LogsOutcome.Unreachable when sent < Sends:
                    await Task.Delay(SendInterval, clock, cancellationToken);
                    continue;
                default:
                    logger.LogWarning("The answer to logs {Ask} was dropped: the platform answered it {Outcome}.", answer.Id, outcome);
                    return;
            }
        }
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Id();
}
