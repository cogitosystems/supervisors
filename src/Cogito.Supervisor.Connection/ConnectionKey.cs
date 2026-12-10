using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// A connection key, as the web app shows it once (spike #138), in one of two forms (protocol 1.11, ADR-0074): the
/// enrolment token alone (<c>c2s_…</c>), meaning the platform the supervisor's configuration names and the id derived
/// from the token; or base64url JSON of the platform's address, the token and, optionally, the node's id, derived from
/// the token when absent. Either is resolved once, where it is read, to the address, id and token. The platform makes
/// it; the two share no code, as the rest of the wire does not.
/// </summary>
public sealed record ConnectionKey(Uri PlatformBaseUrl, string NodeId, string EnrollmentToken)
{
    /// <summary>What begins every supervisor enrolment token (cogito2 ADR-0572).</summary>
    public const string TokenPrefix = "c2s_";

    private const int TokenCharacters = 43; // 32 bytes, base64url, unpadded
    private const string IdPrefix = "cogito2-supervisor-id|";

    /// <summary>
    /// Reads <paramref name="key"/>, a bare token resolving to <paramref name="defaultAddress"/>, or answers
    /// <see langword="false"/> for anything that is not a whole key.
    /// </summary>
    public static bool TryParse(string? key, Uri? defaultAddress, [NotNullWhen(true)] out ConnectionKey? connectionKey) =>
        TryParse(key, defaultAddress, out connectionKey, out _);

    /// <summary>
    /// Reads <paramref name="key"/> as <see cref="TryParse(string?, Uri?, out ConnectionKey?)"/> does, with
    /// <paramref name="refusal"/> saying why a bare token cannot be read when no address is configured for it, and
    /// otherwise <see langword="null"/>. The refusal never contains the key.
    /// </summary>
    public static bool TryParse(string? key, Uri? defaultAddress, [NotNullWhen(true)] out ConnectionKey? connectionKey, out string? refusal)
    {
        connectionKey = null;
        refusal = null;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var trimmed = key.Trim();
        if (IsToken(trimmed))
        {
            if (defaultAddress is null)
            {
                refusal = "A connection key that is a token alone needs the supervisor's platform: set Connection:PlatformBaseUrl, or use the key with its address.";
                return false;
            }

            connectionKey = new ConnectionKey(defaultAddress, SupervisorIdOf(trimmed), trimmed);
            return true;
        }

        try
        {
            var content = JsonSerializer.Deserialize(Base64Url.DecodeFromChars(trimmed), ConnectionKeyJsonContext.Default.Content);
            if (content is null
                || !Uri.TryCreate(content.Url, UriKind.Absolute, out var url)
                || string.IsNullOrEmpty(content.Token))
            {
                return false;
            }

            connectionKey = new ConnectionKey(url, string.IsNullOrEmpty(content.Id) ? SupervisorIdOf(content.Token) : content.Id, content.Token);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads <paramref name="key"/>, throwing <see cref="FormatException"/> for anything that is not a whole key.</summary>
    public static ConnectionKey Parse(string key, Uri? defaultAddress) =>
        TryParse(key, defaultAddress, out var connectionKey, out var refusal)
            ? connectionKey
            : throw new FormatException(refusal ?? "That is not a connection key.");

    /// <summary>Whether <paramref name="key"/> is a bare token: <c>c2s_</c> and 43 base64url characters.</summary>
    public static bool IsToken(string? key) =>
        key is { Length: TokenCharacters + 4 }
        && key.StartsWith(TokenPrefix, StringComparison.Ordinal)
        && key.AsSpan(TokenPrefix.Length).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_") < 0;

    /// <summary>
    /// The supervisor's id its enrolment token derives (protocol 1.11): the first 16 bytes of
    /// SHA-256 of <c>cogito2-supervisor-id|</c> and the token, as 32 lower-case hexadecimal digits.
    /// </summary>
    public static string SupervisorIdOf(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(IdPrefix + token)).AsSpan(0, 16));
    }

    /// <summary>The configured address as an absolute http(s) URI, or none.</summary>
    public static Uri? AddressOf(string? configured) =>
        Uri.TryCreate(configured?.Trim(), UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
            ? address
            : null;

    /// <summary>The key as one string, always the JSON form with its id, as <see cref="TryParse(string?, Uri?, out ConnectionKey?)"/> reads it.</summary>
    public string Encode() =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(
            new Content(this.PlatformBaseUrl.ToString(), this.NodeId, this.EnrollmentToken), ConnectionKeyJsonContext.Default.Content));

    internal sealed record Content(string? Url, string? Id, string? Token);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ConnectionKey.Content))]
internal sealed partial class ConnectionKeyJsonContext : JsonSerializerContext
{
}
