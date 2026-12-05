using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// A provider whose harnesses' machines are its to keep up to date (feature 0029, ADR-0043): the environment, where its
/// kind is machine-bound (<c>local</c>), or each harness's, where its kind makes a machine per harness (<c>azure</c>). It
/// is optional beside <see cref="IHarnessProvider"/>: a provider that doesn't implement it has no machines, and the
/// supervisor reads and reports none. A provider never reads a machine while it acts on a harness there: Setup assumes one
/// target at a time on a machine (launcher contract <c>2.2</c>). It carries out the machine work the platform gives
/// (ADR-0044, launcher contract <c>2.3</c>): each work method is safe to repeat, as a harness action is, runs under the
/// machine's lock, and ends as a harness action does: returning is done, <see cref="WorkFailedException"/> failed. The
/// supervisor reads and reports the machine after each.
/// </summary>
public interface IMachineProvider
{
    /// <summary>The machines it has now: an environment's (its catalogue key) or a harness's (32 hexadecimal digits).</summary>
    Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The machine's state as Setup's <c>machine-status</c> says it is; <see langword="null"/> when it can't be read now (a
    /// deallocated VM, a stopped harness's). One that can't be read for another reason throws, saying why.
    /// </summary>
    Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken);

    /// <summary>
    /// <c>configure</c>: reports <see cref="MachinePhases.Running"/> and configures the machine's updates to the level the
    /// assignment names, with Setup's <c>machine-configure --maintenance &lt;level&gt;</c>.
    /// </summary>
    Task ConfigureAsync(IMachineWorkReporter work, CancellationToken cancellationToken);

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

/// <summary>The phases a supervisor reports of a piece of machine work (feature 0029, ADR-0044).</summary>
public static class MachinePhases
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Rebooting = "rebooting";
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

    /// <summary>Reports a phase, with a message for people.</summary>
    /// <exception cref="AssignmentLostException">The work is no longer this supervisor's: stop.</exception>
    Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// One of a provider's machines (ADR-0043): exactly one of <paramref name="Environment"/>, the catalogue key of a
/// machine-bound environment, or <paramref name="Harness"/>, the harness's id as 32 hexadecimal digits.
/// </summary>
public sealed record Machine(string? Environment, string? Harness)
{
    /// <summary>The machine of a machine-bound environment.</summary>
    public static Machine OfEnvironment(string environment) => new(environment, null);

    /// <summary>The machine of a harness, named by its id in any form a GUID takes; written as 32 hexadecimal digits.</summary>
    public static Machine OfHarness(string harness) =>
        new(null, Guid.TryParse(harness, out var id) ? id.ToString("N") : harness);

    /// <summary>The machine a piece of machine work names: its harness's where it names one, else its environment's.</summary>
    public static Machine Of(MachineAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        return assignment.Harness is { } harness ? OfHarness(harness) : OfEnvironment(assignment.Environment ?? string.Empty);
    }

    /// <summary>What tells it apart from every other machine: <c>environment:&lt;key&gt;</c> or <c>harness:&lt;id&gt;</c>.</summary>
    public string Key => this.Harness is { } harness ? $"harness:{harness}" : $"environment:{this.Environment}";

    /// <summary>The machine as a log line names it: <c>environment default</c>, <c>harness 0f8e…</c>.</summary>
    public override string ToString() => this.Harness is { } harness ? $"harness {harness}" : $"environment {this.Environment}";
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
