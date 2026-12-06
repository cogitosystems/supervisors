using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Setup;

// The public half of the key pair Setup's install-key makes for a harness's next install (launcher contract 2.4,
// ADR-0056), and the keys a supervisor seals to it: HPKE base mode, DHKEM(P-256, HKDF-SHA256), HKDF-SHA256,
// AES-256-GCM (protocol/sealing.md's suite), no AAD, info binding the harness and the option, the value enc followed by
// the ciphertext in base64url without padding. A value opens once, on that machine, for that harness and option.
public sealed class InstallKey
{
    // The JSON field install-key's last line holds the point in.
    public const string Field = "public_key";

    private readonly byte[] point;

    private InstallKey(byte[] point) => this.point = point;

    // install-key's public key: the last line of its output that starts with {, its public_key an uncompressed P-256
    // point in base64url; none for anything else.
    public static InstallKey? Parse(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.LastOrDefault(line => line.StartsWith('{')) is not { } last)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(last);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(Field, out var field) ||
                field.ValueKind != JsonValueKind.String ||
                field.GetString() is not { } encoded ||
                !Base64Url.IsValid(encoded))
            {
                return null;
            }

            var point = Base64Url.DecodeFromChars(encoded);
            return Hpke.IsPoint(point) ? new InstallKey(point) : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // The info --key-sealed's value is sealed under: the connection key, for this harness alone.
    // harness: 32 hexadecimal digits.
    public static string ConnectionInfo(string harness) => $"cogito-gateway:connection:{harness}";

    // The info --store-key-sealed's value is sealed under: the store key, for this harness alone.
    public static string StoreInfo(string harness) => $"cogito-gateway:store:{harness}";

    // The uncompressed point, for tests.
    public ReadOnlySpan<byte> Point => this.point;

    // key sealed to this install key under info, as the option's value.
    public string Seal(string info, string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(info);
        ArgumentException.ThrowIfNullOrEmpty(key);
        var plaintext = Encoding.UTF8.GetBytes(key);
        try
        {
            return Base64Url.EncodeToString(Hpke.Seal(this.point, Encoding.UTF8.GetBytes(info), [], plaintext));
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
