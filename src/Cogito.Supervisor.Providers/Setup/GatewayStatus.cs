using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Providers.Setup;

/// <summary>
/// What Setup's <c>status --harness</c> says one harness's gateway is (launcher contract <c>2.1</c>, ADR-0028,
/// ADR-0041), read before every action and again after one that leaves the harness started: the version installed for
/// it and its key source, whether its data folder holds a connection, whether its service is active, and its version's
/// agent runtime and sandbox, <see langword="null"/> when it has none or Setup is a <c>2.0</c> one, which writes neither.
/// A field may be added to it; one this supervisor does not know is ignored.
/// </summary>
public sealed record GatewayStatus(string? Installed, string? KeySource, bool Connected, bool Active, string? Runtime = null, string? Sandbox = null)
{
    /// <summary>A harness Setup holds nothing of.</summary>
    public static GatewayStatus Nothing { get; } = new(null, null, false, false);

    /// <summary>Whether Setup holds anything of the harness: a gateway installed, or a data folder kept.</summary>
    [JsonIgnore]
    public bool Exists => this.Installed is not null || this.Connected;

    /// <summary>What the machine holds of the harness, as a person reads it, for a failure that names it.</summary>
    [JsonIgnore]
    public string Description =>
        (this.Connected, this.Installed) switch
        {
            (false, null) => "nothing",
            (false, { } version) => $"a gateway at version {version} that is not connected",
            (true, null) => "its kept data, with nothing installed",
            (true, { } version) => $"its gateway at version {version}",
        };

    /// <summary>
    /// What a started harness's report adds of its runtime and sandbox (feature 0027, ADR-0041), or <see langword="null"/>
    /// when it has neither: <c>its runtime is waiting for its configuration, and its sandbox is ready</c>. A value this
    /// supervisor does not know is said as it is.
    /// </summary>
    [JsonIgnore]
    public string? Parts
    {
        get
        {
            string?[] said =
            [
                this.Runtime switch
                {
                    null => null,
                    "running" => "its runtime is running",
                    "waiting" => "its runtime is waiting for its configuration",
                    "failed" => "its runtime failed",
                    "stopped" => "its runtime is stopped",
                    { } other => $"its runtime is {other}",
                },
                this.Sandbox switch
                {
                    null => null,
                    "ready" => "its sandbox is ready",
                    "unavailable" => "its sandbox is unavailable",
                    { } other => $"its sandbox is {other}",
                },
            ];

            var parts = said.OfType<string>().ToArray();
            return parts.Length == 0 ? null : string.Join(", and ", parts);
        }
    }

    /// <summary>The status in Setup's output: its last line that is a JSON object, or <see langword="null"/> when there is none.</summary>
    public static GatewayStatus? Parse(IEnumerable<string> lines)
    {
        foreach (var line in lines.Reverse())
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                return JsonSerializer.Deserialize(line, GatewayStatusJsonContext.Default.GatewayStatus);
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
[JsonSerializable(typeof(GatewayStatus))]
internal sealed partial class GatewayStatusJsonContext : JsonSerializerContext;
