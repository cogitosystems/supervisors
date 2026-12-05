using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Host.Tests.Work;

/// <summary>A reporter that records the phases a provider reports of a piece of machine work (feature 0029).</summary>
internal sealed class FakeMachineReporter(MachineAssignment assignment) : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    public List<(string Phase, string? Message)> Reports { get; } = [];

    /// <summary>A machine's work, as the platform gives it: an environment's key, or a harness's id.</summary>
    public static MachineAssignment Of(string action, string? environment = null, string? harness = null, string? maintenance = "managed", int epoch = 1) =>
        new(environment, harness, epoch, DateTimeOffset.UtcNow.AddMinutes(5), action, maintenance);

    public Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message));
        }

        return Task.CompletedTask;
    }
}
