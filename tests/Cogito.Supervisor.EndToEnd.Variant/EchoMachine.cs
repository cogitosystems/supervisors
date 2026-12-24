using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Providers;

namespace Cogito.Supervisor.EndToEnd.Variant;

/// <summary>
/// The provider <c>echo-test</c> with a machine (feature 0029), when <c>Echo:Machine</c> is true: its harnesses as
/// <see cref="EchoProvider"/> runs them, and its machines: any held at its environment's location, named by the id <c>held</c>
/// gives (feature 0061, ADR-0076), which reads as <see cref="Status"/> says, as Setup's <c>machine-status</c> would, and whose
/// machine work, lifecycle actions included, reports its phase and changes nothing. Without it, the variant has no machines, as <c>process</c> has none.
/// </summary>
internal sealed class EchoMachine(IHarnessProvider harnesses, string location) : IHarnessProvider, IMachineProvider, IMachineLogs
{
    // What the machine's logs read, with the supervisor's own heartbeat interval nowhere in them.
    public static readonly LogEntry[] LatestLogs =
    [
        new(DateTimeOffset.Parse("2026-12-23T14:02:11Z", System.Globalization.CultureInfo.InvariantCulture), "error", "cogito-gateway", "gateway", "The store didn't open: http://mirror:hunter2@mirror.example/", false),
    ];

    /// <summary>What the machine is said to be.</summary>
    public static readonly MachineStatus Status = new(
        "ubuntu 24.04",
        12,
        3,
        false,
        DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        "security");

    public string Kind => harnesses.Kind;

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.DeployAsync(work, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.UpdateAsync(work, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.RestartAsync(work, cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.StopAsync(work, cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.StartAsync(work, cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => harnesses.RemoveAsync(work, cancellationToken);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => harnesses.PreflightAsync(cancellationToken);

    public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) => harnesses.LocationAsync(environment, cancellationToken);

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) => harnesses.TypesAsync(environment, cancellationToken);

    public Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken) =>
        Task.FromResult(machine.Location == location ? Status : null);

    public Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken) =>
        Task.FromResult(machine.Location == location ? MachineLogs.Done(LatestLogs, harness is null ? [] : ["sandbox"]) : MachineLogs.Failed("Not this machine's location."));

    public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Provisioning, $"Provisioning {work.Machine} at size {work.Assignment.Size}, version {work.Assignment.Version}.", cancellationToken);

    public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Starting, $"Starting {work.Machine}.", cancellationToken);

    public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Stopping, $"Stopping {work.Machine}.", cancellationToken);

    public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Removing, $"Removing {work.Machine}.", cancellationToken);

    public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Running, $"Configuring the machine's updates: {work.Assignment.Maintenance}.", cancellationToken);

    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Running, "Updating the machine's packages.", cancellationToken);

    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        work.ReportAsync(MachinePhases.Rebooting, "Rebooting the machine.", cancellationToken);
}
