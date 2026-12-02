using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// A connection key, as the web app shows it once (spike #138): the platform's address, the node's id and its single-use
/// enrollment token, as base64url JSON, so that whoever installs the node copies one string. The platform makes it;
/// the two share no code, as the rest of the wire does not.
/// </summary>
public sealed record ConnectionKey(Uri PlatformBaseUrl, string NodeId, string EnrollmentToken)
{
    /// <summary>Reads <paramref name="key"/>, or answers <see langword="false"/> for anything that is not a whole key.</summary>
    public static bool TryParse(string? key, [NotNullWhen(true)] out ConnectionKey? connectionKey)
    {
        connectionKey = null;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        try
        {
            var content = JsonSerializer.Deserialize(Base64Url.DecodeFromChars(key.Trim()), ConnectionKeyJsonContext.Default.Content);
            if (content is null
                || !Uri.TryCreate(content.Url, UriKind.Absolute, out var url)
                || string.IsNullOrEmpty(content.Id)
                || string.IsNullOrEmpty(content.Token))
            {
                return false;
            }

            connectionKey = new ConnectionKey(url, content.Id, content.Token);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }

    /// <summary>The key as one string, as the web app shows it and <see cref="TryParse"/> reads it.</summary>
    public string Encode() =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(
            new Content(this.PlatformBaseUrl.ToString(), this.NodeId, this.EnrollmentToken), ConnectionKeyJsonContext.Default.Content));

    /// <summary>Reads <paramref name="key"/>, throwing <see cref="FormatException"/> for anything that is not a whole key.</summary>
    public static ConnectionKey Parse(string key) =>
        TryParse(key, out var connectionKey) ? connectionKey : throw new FormatException("That is not a connection key.");

    internal sealed record Content(string? Url, string? Id, string? Token);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ConnectionKey.Content))]
internal sealed partial class ConnectionKeyJsonContext : JsonSerializerContext
{
}
