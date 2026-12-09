using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;

namespace Cogito.Supervisor.Providers.Gcp;

// An Ed25519 key pair made in memory (R10, ADR-0068), never written anywhere: its private half (the 32-byte seed) and
// public half, and the public key as OpenSSH writes it on one line, which OS Login is given.
internal sealed class LoginKey
{
    public const string Algorithm = "ssh-ed25519";

    private readonly byte[] seed;

    private LoginKey(byte[] seed)
    {
        this.seed = seed;
        this.Public = new Ed25519PrivateKeyParameters(seed).GeneratePublicKey().GetEncoded();
        this.OpenSsh = $"{Algorithm} {Convert.ToBase64String(Blob(this.Public))} cogito-supervisor";
    }

    // The public key's 32 bytes.
    public byte[] Public { get; }

    // "ssh-ed25519 <base64> cogito-supervisor"
    public string OpenSsh { get; }

    // k || A, as RFC 8032 has it and SSH.NET's ED25519Key takes it.
    public byte[] PrivateKeyData => [.. this.seed, .. this.Public];

    public static LoginKey Make() => new(RandomNumberGenerator.GetBytes(32));

    // An Ed25519 public key's SSH wire form: string "ssh-ed25519", string key.
    public static byte[] Blob(ReadOnlySpan<byte> publicKey)
    {
        var name = Encoding.ASCII.GetBytes(Algorithm);
        var blob = new byte[4 + name.Length + 4 + publicKey.Length];
        BinaryPrimitives.WriteInt32BigEndian(blob, name.Length);
        name.CopyTo(blob, 4);
        BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(4 + name.Length), publicKey.Length);
        publicKey.CopyTo(blob.AsSpan(8 + name.Length));
        return blob;
    }

    // The base64 of a host key as guest attributes publish it, with or without its type before it and a comment after.
    public static string? Base64Of(string? published)
    {
        if (string.IsNullOrWhiteSpace(published))
        {
            return null;
        }

        var parts = published.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts[0] == Algorithm ? parts.ElementAtOrDefault(1) : parts[0];
    }
}
