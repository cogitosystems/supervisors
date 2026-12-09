using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// Where an environment is (ADR-0064, ADR-0065): 32 lower-case hexadecimal digits a supervisor derives, never configures,
/// under one context published here. On a machine, systemd's app-specific machine id; in a cloud, an HMAC of the scope
/// the supervisor acts in. Neither can be turned back into the id it came from.
/// </summary>
public static partial class Locations
{
    /// <summary>The context of every location (ADR-0065). It never changes: a new one would move every environment.</summary>
    public const string ContextId = "63a1b00a387e49ad8f61bc9fe700976f";

    private static readonly byte[] Context = Convert.FromHexString(ContextId);

    /// <summary>
    /// A machine's location: what <c>systemd-id128 machine-id --app-specific=63a1b00a387e49ad8f61bc9fe700976f</c>
    /// prints for the machine id <paramref name="machineId"/> (32 hexadecimal digits, as <c>/etc/machine-id</c> holds
    /// it): HMAC-SHA256 keyed by the machine id over the context, its first 16 bytes shaped as a version 4 UUID.
    /// </summary>
    /// <exception cref="FormatException">It is not 32 hexadecimal digits.</exception>
    public static string OfMachine(string machineId)
    {
        ArgumentNullException.ThrowIfNull(machineId);
        var id = machineId.Trim();
        if (!Hex().IsMatch(id))
        {
            throw new FormatException("A machine id is 32 hexadecimal digits.");
        }

        return Shaped(HMACSHA256.HashData(Convert.FromHexString(id), Context));
    }

    /// <summary>
    /// A cloud scope's location: HMAC-SHA256 keyed by the context over its parts joined by <c>/</c>, in lower case
    /// (<c>azure/&lt;subscription&gt;/&lt;resource group&gt;/&lt;region&gt;</c>), its first 16 bytes shaped as a
    /// version 4 UUID.
    /// </summary>
    public static string OfScope(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("A scope has at least one part, and none is empty.", nameof(parts));
        }

        var scope = string.Join('/', parts.Select(part => part.Trim())).ToLowerInvariant();
        return Shaped(HMACSHA256.HashData(Context, Encoding.UTF8.GetBytes(scope)));
    }

    /// <summary>Whether <paramref name="value"/> is a location: 32 lower-case hexadecimal digits.</summary>
    public static bool IsLocation(string? value) => value is not null && Lower().IsMatch(value);

    // the first 16 bytes, with the version (4) and variant (RFC 4122) bits set, as systemd's sd_id128_make_v4_uuid does
    private static string Shaped(byte[] hash)
    {
        var id = hash.AsSpan(0, 16).ToArray();
        id[6] = (byte)((id[6] & 0x0F) | 0x40);
        id[8] = (byte)((id[8] & 0x3F) | 0x80);
        return Convert.ToHexStringLower(id);
    }

    [GeneratedRegex("^[0-9a-fA-F]{32}$")]
    private static partial Regex Hex();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Lower();
}
