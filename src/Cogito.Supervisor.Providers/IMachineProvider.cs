using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// A provider whose harnesses' machines are its to keep up to date (feature 0029, ADR-0043): the environment, where its
/// kind is machine-bound (<c>local</c>), or each harness's, where its kind makes a machine per harness (<c>azure</c>). It
/// is optional beside <see cref="IHarnessProvider"/>: a provider that doesn't implement it has no machines, and the
/// supervisor reads and reports none. A provider never reads a machine while it acts on a harness there: Setup assumes one
/// target at a time on a machine (launcher contract <c>2.2</c>).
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
