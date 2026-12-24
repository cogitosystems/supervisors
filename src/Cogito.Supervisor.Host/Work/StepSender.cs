using System.Text;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Work;

// An attempt's own sender (feature 0087 R10, ADR-0093): sends its steps in the order they ended, never holding the work.
// A transport failure or 5xx is tried twice more, two seconds apart; 413 once more with the output's last half; 404 stops
// the sender, for an older platform or an attempt gone; any other refusal gives that step up. Once the attempt has ended
// it keeps sending for at most 30 seconds; what is left then, or when the supervisor stops, is lost, logged as a count.
internal static class StepSender
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(30);

    // How many times a step is sent in all while the platform can't be reached.
    public const int Attempts = 3;

    public static async Task RunAsync(ConnectionClient client, string nodeId, StepScope scope, ILogger logger, TimeProvider clock, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var sending = SendAllAsync(client, nodeId, scope, logger, clock, drain.Token);

        await Task.WhenAny(sending, scope.Ended);
        if (!sending.IsCompleted)
        {
            try
            {
                await sending.WaitAsync(DrainLimit, clock, stopping);
            }
            catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
            {
                // the drain's time is up, or the supervisor stops: what is left is lost
                await drain.CancelAsync();
            }
        }

        var left = await sending;
        if (left > 0)
        {
            logger.LogWarning(
                "{Count} steps of {Work} {Subject} at epoch {Epoch} were not sent: {Reason}.",
                left,
                scope.Work,
                scope.Subject,
                scope.Epoch,
                stopping.IsCancellationRequested ? "the supervisor is stopping" : $"they were still queued {DrainLimit.TotalSeconds:0} seconds after the attempt ended");
        }

        if (scope.Dropped > 0)
        {
            logger.LogWarning(
                "{Count} steps of {Work} {Subject} at epoch {Epoch} were dropped: {Capacity} were already waiting to be sent.",
                scope.Dropped,
                scope.Work,
                scope.Subject,
                scope.Epoch,
                StepScope.Capacity);
        }
    }

    // Sends each step as it is queued until the attempt's queue is done, the platform says there is no such attempt, or
    // the drain is cut short; answers how many were left unsent.
    private static async Task<int> SendAllAsync(ConnectionClient client, string nodeId, StepScope scope, ILogger logger, TimeProvider clock, CancellationToken cancellationToken)
    {
        try
        {
            while (await scope.Queue.WaitToReadAsync(cancellationToken))
            {
                while (scope.Queue.TryPeek(out var step))
                {
                    if (!await SendAsync(client, nodeId, step, logger, clock, cancellationToken))
                    {
                        return 0;
                    }

                    scope.Queue.TryRead(out _);
                }
            }

            return 0;
        }
        catch (OperationCanceledException)
        {
            var left = 0;
            while (scope.Queue.TryRead(out _))
            {
                left++;
            }

            return left;
        }
    }

    // Sends one step under the rules; false when nothing more is to be sent for the attempt (404).
    private static async Task<bool> SendAsync(ConnectionClient client, string nodeId, Step step, ILogger logger, TimeProvider clock, CancellationToken cancellationToken)
    {
        var sending = step;
        var halved = false;
        var attempt = 1;
        while (true)
        {
            var outcome = await client.SendStepAsync(nodeId, sending, cancellationToken);
            switch (outcome)
            {
                case StepOutcome.Recorded:
                    logger.LogDebug(
                        "Step {Number} of {Work} {Subject} at epoch {Epoch}: {Name} {Outcome}",
                        step.Number,
                        step.Work,
                        step.Subject,
                        step.Epoch,
                        step.Name,
                        step.Outcome);
                    return true;

                case StepOutcome.NoAttempt:
                    logger.LogDebug(
                        "The platform knows no attempt {Work} {Subject} at epoch {Epoch} (404), or no steps: nothing more is sent for it.",
                        step.Work,
                        step.Subject,
                        step.Epoch);
                    return false;

                case StepOutcome.TooLarge when !halved:
                    sending = Halved(sending);
                    halved = true;
                    continue;

                case StepOutcome.Unreachable when attempt < Attempts:
                    attempt++;
                    await Task.Delay(RetryDelay, clock, cancellationToken);
                    continue;

                default:
                    logger.LogWarning(
                        "Step {Number} of {Work} {Subject} at epoch {Epoch}, {Name}, was given up: {Reason}.",
                        step.Number,
                        step.Work,
                        step.Subject,
                        step.Epoch,
                        step.Name,
                        outcome switch
                        {
                            StepOutcome.Unreachable => $"the platform could not be reached in {Attempts} tries",
                            StepOutcome.TooLarge => "the platform refused it as too large, with half its output too",
                            _ => "the platform refused it",
                        });
                    return true;
            }
        }
    }

    // The step with the last half of its output, cut.
    private static Step Halved(Step step) =>
        step.Output is { } output
            ? step with { Output = StepOutput.Last(output, Encoding.UTF8.GetByteCount(output) / 2), Cut = true }
            : step with { Cut = true };
}
