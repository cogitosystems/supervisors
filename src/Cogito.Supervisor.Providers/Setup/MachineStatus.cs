using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Providers.Setup;

/// <summary>
/// What Setup's <c>status</c> says the machine holds (ADR-0343), read before every action: the version installed and
/// its key source, whether the machine holds a connection and as which harness, and whether the gateway's service is
/// active. A field may be added to it; one this supervisor does not know is ignored.
/// </summary>
/// <param name="Harness">The harness the machine was last connected as, 32 hexadecimal digits; none when it cannot say.</param>
public sealed record MachineStatus(string? Installed, string? KeySource, bool Connected, string? Harness, bool Active)
{
    /// <summary>A machine that holds nothing.</summary>
    public static MachineStatus Nothing { get; } = new(null, null, false, null, false);

    /// <summary>Whether the machine is connected as <paramref name="harness"/> (32 hexadecimal digits).</summary>
    public bool Holds(string harness) => this.Connected && string.Equals(this.Harness, harness, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the machine holds, as a person reads it, for a failure that names it.</summary>
    public string Description =>
        (this.Connected, this.Harness, this.Installed) switch
        {
            (false, _, null) => "no harness",
            (false, _, { } version) => $"a gateway at version {version} that is not connected",
            (true, null, _) => "a harness it cannot name (connected before Setup recorded which)",
            (true, { } harness, null) => $"harness {harness}'s kept data, with nothing installed",
            (true, { } harness, { } version) => $"harness {harness} at version {version}",
        };

    /// <summary>The status in Setup's output: its last line that is a JSON object, or <see langword="null"/> when there is none.</summary>
    public static MachineStatus? Parse(IEnumerable<string> lines)
    {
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

/// <summary><c>status</c>'s line, snake_case like every wire (ADR-0098).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(MachineStatus))]
internal sealed partial class MachineStatusJsonContext : JsonSerializerContext;
