using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Host.Tests.Work;

/// <summary>
/// A reporter that records the phases a provider reports of a piece of machine work (feature 0029), on its machine as the
/// supervisor holds it (feature 0061): at <paramref name="location"/>, by default <see cref="FakeReporter.Location"/>.
/// </summary>
internal sealed class FakeMachineReporter(MachineAssignment assignment, string? location = null) : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    public Machine Machine { get; set; } = Machine.Of(assignment.Machine, location ?? FakeReporter.Location);

    public ConfiguredEnvironment? Environment { get; set; }

    public List<(string Phase, string? Message)> Reports { get; } = [];

    /// <summary>A machine's work, as the platform gives it, naming the machine by its id (protocol 1.12).</summary>
    public static MachineAssignment Of(
        string action,
        string machine = FakeReporter.MachineId,
        string? maintenance = "managed",
        int epoch = 1,
        string? size = null,
        string? version = null,
        IReadOnlyList<WorkBundle>? bundles = null) =>
        new(machine, epoch, DateTimeOffset.UtcNow.AddMinutes(5), action, maintenance, size, version, bundles);

    public Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message));
        }

        return Task.CompletedTask;
    }
}
