using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Providers.Setup;

/// <summary>
/// What Setup's <c>status --harness</c> says one harness's gateway is (launcher contract <c>2.0</c>, ADR-0028), read
/// before every action: the version installed for it and its key source, whether its data folder holds a connection,
/// and whether its service is active. A field may be added to it; one this supervisor does not know is ignored.
/// </summary>
public sealed record GatewayStatus(string? Installed, string? KeySource, bool Connected, bool Active)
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
