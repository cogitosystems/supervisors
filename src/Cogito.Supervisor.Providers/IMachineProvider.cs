using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// A provider whose harnesses' machines are its to keep (feature 0029, ADR-0043): the machines the platform has the
/// supervisor hold (protocol <c>1.12</c>, ADR-0076), each by its id. Where its kind is machine-bound (<c>local</c>) its one
/// machine is its own host; otherwise (<c>azure</c>, <c>aws</c>, <c>gcp</c>) it makes a server per machine, and runs its
/// lifecycle as the platform says (ADR-0075): <see cref="ProvisionAsync"/>, <see cref="StartAsync"/>,
/// <see cref="StopAsync"/> and <see cref="DeprovisionAsync"/>, which a machine-bound provider fails. It is optional
/// beside <see cref="IHarnessProvider"/>: a provider that doesn't implement it has no machines, and the supervisor reads
/// and reports none. A provider never reads a machine while it acts on a harness there: Setup assumes one target at a time
/// on a machine (launcher contract <c>2.2</c>), so every harness action, machine work and read on one machine runs under
/// its lock (<see cref="MachineLocks"/>). Each work method is safe to repeat, as a harness action is, and ends as a
/// harness action does: returning is done, <see cref="WorkFailedException"/> failed. The supervisor reads and reports
/// the machine after each, unless it is gone or stopped.
/// </summary>
public interface IMachineProvider
{
    /// <summary>
    /// The machine's state as Setup's <c>machine-status</c> says it is; <see langword="null"/> when it can't be read now (no
    /// server yet, or one stopped). One that can't be read for another reason throws, saying why.
    /// </summary>
    Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken);

    /// <summary>
    /// <c>provision</c> (ADR-0075, ADR-0077): reports <see cref="MachinePhases.Provisioning"/>; a server there and tagged as
    /// the machine's has its bootstrap checked and is done; otherwise it is made at the work's size in the machine's
    /// environment, bootstrapped with the work's bundle, and waited for.
    /// </summary>
    Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary><c>start</c>: reports <see cref="MachinePhases.Starting"/>, starts the server (done when it runs) and waits for it.</summary>
    Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary><c>stop</c>: reports <see cref="MachinePhases.Stopping"/> and stops the server (done when it is stopped already).</summary>
    Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary>
    /// <c>deprovision</c>: reports <see cref="MachinePhases.Removing"/> and deletes the server, whatever it holds, with its
    /// disk, interface and address; done when there is none.
    /// </summary>
    Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary>
    /// <c>maintain</c> (<c>configure</c> before protocol <c>1.12</c>): reports <see cref="MachinePhases.Running"/> and
    /// configures the machine's updates to the level the work names, with Setup's <c>machine-configure --maintenance
    /// &lt;level&gt;</c>.
    /// </summary>
    Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary>
    /// <c>update</c>: reports <see cref="MachinePhases.Running"/> and installs the machine's pending updates with Setup's
    /// <c>machine-update</c>, which stops no harness. One that would leave a dependency below its minimum fails, with
    /// Setup's line naming it.
    /// </summary>
    Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

    /// <summary>
    /// <c>reboot</c>: reports <see cref="MachinePhases.Rebooting"/> and reboots the machine; no <c>done</c> follows, since
    /// the platform ends it once the machine is back (cogito2 spec 0267, R17). A provider whose machine is the one it runs on
    /// returns before the reboot takes it down.
    /// </summary>
    Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken);
}

/// <summary>The phases a supervisor reports of a piece of machine work (feature 0029, ADR-0044; feature 0061, ADR-0075).</summary>
public static class MachinePhases
{
    public const string Pending = "pending";
    public const string Provisioning = "provisioning";
    public const string Starting = "starting";
    public const string Running = "running";
    public const string Stopping = "stopping";
    public const string Rebooting = "rebooting";
    public const string Removing = "removing";
    public const string Done = "done";
    public const string Failed = "failed";
}

/// <summary>
/// What a provider tells the platform while it carries out a piece of machine work (ADR-0044): each phase it reaches,
/// which also renews the assignment. The end, done or failed, is the supervisor's to report, from how the provider's work
/// method returned.
/// </summary>
public interface IMachineWorkReporter
{
    /// <summary>The machine work being carried out.</summary>
    MachineAssignment Assignment { get; }

    /// <summary>The machine it names, with its location, as the supervisor holds it (protocol <c>1.12</c>, ADR-0076).</summary>
    Machine Machine { get; }

    /// <summary>
    /// The environment the machine's location names, of those the configuration declares (ADR-0064): its region, for a
    /// cloud kind. The supervisor fails work on a machine held at a location it doesn't declare before its provider is asked.
    /// </summary>
    ConfiguredEnvironment? Environment { get; }

    /// <summary>Reports a phase, with a message for people.</summary>
    /// <exception cref="AssignmentLostException">The work is no longer this supervisor's: stop.</exception>
    Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// A machine the supervisor holds (protocol <c>1.12</c>, ADR-0076): its <paramref name="Id"/>, 32 lower-case hexadecimal
/// digits, and the <paramref name="Location"/> of its environment (ADR-0064), as <c>GET work</c>'s <c>held</c> gives them.
/// </summary>
public sealed record Machine(string Id, string Location)
{
    /// <summary>The machine, its id in any form a GUID takes written as 32 lower-case hexadecimal digits.</summary>
    public static Machine Of(string id, string location) =>
        new(Guid.TryParse(id, out var parsed) ? parsed.ToString("N") : id, location);

    /// <summary>What tells it apart from every other machine: its id.</summary>
    public string Key => this.Id;

    /// <summary>The machine as a log line names it: <c>machine 3f8e…</c>.</summary>
    public override string ToString() => $"machine {this.Id}";
}

/// <summary>
/// What Setup's <c>machine-status</c> says a machine is (launcher contract <c>2.2</c>, cogito2 spec 0267 R2): its
/// operating system (<c>ID</c> and <c>VERSION_ID</c>), the updates pending and how many of them are security updates
/// (<see langword="null"/> where the package manager can't say), whether a reboot is required, when it was last updated
/// and booted, and the maintenance level Setup last configured (<c>off</c>, <c>security</c> or <c>managed</c>, or
/// <see langword="null"/>). A field may be added to it; one this supervisor does not know is ignored.
/// </summary>
public sealed record MachineStatus(
    string? Os,
    int UpdatesPending,
    int? SecurityUpdatesPending,
    bool RebootRequired,
    DateTimeOffset? LastUpdatedAt,
    DateTimeOffset? BootedAt,
    string? Maintenance)
{
    /// <summary>
    /// What a read logs of it: <c>ubuntu 24.04, 12 pending (3 security), no reboot needed</c>.
    /// </summary>
    [JsonIgnore]
    public string Summary
    {
        get
        {
            var pending = string.Create(CultureInfo.InvariantCulture, $"{this.UpdatesPending} pending");
            if (this.SecurityUpdatesPending is { } security)
            {
                pending += string.Create(CultureInfo.InvariantCulture, $" ({security} security)");
            }

            return $"{this.Os ?? "an unknown system"}, {pending}, {(this.RebootRequired ? "a reboot needed" : "no reboot needed")}";
        }
    }

    /// <summary>The status in Setup's output: its last line that starts with <c>{</c>, or <see langword="null"/> when there is none or it isn't one.</summary>
    public static MachineStatus? Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var line in lines.Reverse())
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                return JsonSerializer.Deserialize(line, MachineStatusJsonContext.Default.MachineStatus);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary><c>machine-status</c>'s line, snake_case like every wire (ADR-0098).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(MachineStatus))]
internal sealed partial class MachineStatusJsonContext : JsonSerializerContext;
