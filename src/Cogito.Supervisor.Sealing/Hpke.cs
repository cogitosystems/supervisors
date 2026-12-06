using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Sealing;

/// <summary>
/// HPKE (RFC 9180) in base mode, single shot: DHKEM(P-256, HKDF-SHA256), HKDF-SHA256 and AES-256-GCM, written once from
/// .NET's ECDH, HKDF and AES-GCM because .NET has no HPKE type (ADR-0270). A sealed value is <c>enc ‖ ciphertext ‖ tag</c>:
/// the sender's ephemeral public key as an uncompressed point (65 bytes), then the AEAD's output. It releases a store
/// key to a node and seals a secret to a gateway (ADR-0273); the browser's <c>hpke.ts</c> is the same suite.
/// </summary>
public static class Hpke
{
    /// <summary>The length of an uncompressed P-256 point, which is what <c>enc</c> and a recipient's key are.</summary>
    public const int PointSize = 65;

    /// <summary>The length of the AEAD's tag.</summary>
    public const int TagSize = 16;

    /// <summary>How much longer a sealed value is than what it seals.</summary>
    public const int Overhead = PointSize + TagSize;

    private const int NonceSize = 12;
    private const int SecretSize = 32;
    private const ushort KemId = 0x0010;
    private const ushort KdfId = 0x0001;

    /// <summary>The AEAD every caller uses: AES-256-GCM.</summary>
    private static readonly Aead Aes256Gcm = new(0x0002, 32);

    private static readonly byte[] Version = "HPKE-v1"u8.ToArray();

    // P-256's field prime and its b coefficient (FIPS 186-4 D.1.2.3)
    private static readonly BigInteger FieldPrime = new(
        Convert.FromHexString("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff"), isUnsigned: true, isBigEndian: true);

    private static readonly BigInteger CurveB = new(
        Convert.FromHexString("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b"), isUnsigned: true, isBigEndian: true);

    /// <summary>
    /// Seals <paramref name="plaintext"/> to <paramref name="recipient"/>, an uncompressed P-256 point, with a new
    /// ephemeral key. <paramref name="info"/> binds what the value is for, so that it opens under nothing else.
    /// </summary>
    /// <exception cref="CryptographicException">The recipient's key is not a point on the curve.</exception>
    public static byte[] Seal(ReadOnlySpan<byte> recipient, ReadOnlySpan<byte> info, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> plaintext)
    {
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Seal(ephemeral, recipient, info, aad, plaintext, Aes256Gcm);
    }

    /// <summary>
    /// Opens what <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
    /// sealed to <paramref name="recipient"/>'s public key under the same <paramref name="info"/> and
    /// <paramref name="aad"/>.
    /// </summary>
    /// <exception cref="CryptographicException">It is not a sealed value, or does not open under this key, info and aad.</exception>
    public static byte[] Open(ECDiffieHellman recipient, ReadOnlySpan<byte> info, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> sealedValue)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        return Open(recipient, info, aad, sealedValue, Aes256Gcm);
    }

    /// <summary>
    /// Whether <paramref name="point"/> is an uncompressed P-256 point on the curve: a key
    /// <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/> seals to.
    /// </summary>
    public static bool IsPoint(ReadOnlySpan<byte> point) =>
        point.Length == PointSize && point[0] == 0x04 && IsOnCurve(point.Slice(1, 32), point.Slice(33, 32));

    /// <summary>The uncompressed point of <paramref name="key"/>'s public half: what a recipient gives a sender.</summary>
    public static byte[] PointOf(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return PointOf(key.ExportParameters(includePrivateParameters: false));
    }

    /// <summary>The uncompressed point a SubjectPublicKeyInfo of a P-256 key holds.</summary>
    /// <exception cref="CryptographicException">It is not the SubjectPublicKeyInfo of a P-256 key.</exception>
    public static byte[] PointOfSpki(ReadOnlySpan<byte> spki)
    {
        using var key = ECDiffieHellman.Create();
        key.ImportSubjectPublicKeyInfo(spki, out var read);
        if (read != spki.Length)
        {
            throw new CryptographicException("The key is not a SubjectPublicKeyInfo.");
        }

        var parameters = key.ExportParameters(includePrivateParameters: false);
        if (parameters.Q.X?.Length != 32 || parameters.Q.Y?.Length != 32)
        {
            throw new CryptographicException("The key is not a P-256 key.");
        }

        return PointOf(parameters);
    }

    internal static byte[] Seal(
        ECDiffieHellman ephemeral,
        ReadOnlySpan<byte> recipient,
        ReadOnlySpan<byte> info,
        ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> plaintext,
        Aead aead)
    {
        using var recipientKey = Import(recipient);
        using var recipientPublic = recipientKey.PublicKey;

        var enc = PointOf(ephemeral);
        var dh = ephemeral.DeriveRawSecretAgreement(recipientPublic);
        var sharedSecret = ExtractAndExpand(dh, enc, recipient);
        var (key, nonce) = KeySchedule(sharedSecret, info, aead);

        var sealedValue = new byte[PointSize + plaintext.Length + TagSize];
        enc.CopyTo(sealedValue, 0);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(
                nonce,
                plaintext,
                sealedValue.AsSpan(PointSize, plaintext.Length),
                sealedValue.AsSpan(PointSize + plaintext.Length, TagSize),
                aad);
            return sealedValue;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dh);
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static byte[] Open(ECDiffieHellman recipient, ReadOnlySpan<byte> info, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> sealedValue, Aead aead)
    {
        if (sealedValue.Length < Overhead)
        {
            throw new CryptographicException("The value is too short to be a sealed one.");
        }

        var enc = sealedValue[..PointSize];
        var ciphertext = sealedValue[PointSize..^TagSize];
        var tag = sealedValue[^TagSize..];

        using var ephemeral = Import(enc);
        using var ephemeralPublic = ephemeral.PublicKey;

        var dh = recipient.DeriveRawSecretAgreement(ephemeralPublic);
        var sharedSecret = ExtractAndExpand(dh, enc, PointOf(recipient));
        var (key, nonce) = KeySchedule(sharedSecret, info, aead);

        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dh);
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>DHKEM's ExtractAndExpand (RFC 9180 §4.1): the shared secret from the Diffie-Hellman output and both public keys.</summary>
    internal static byte[] ExtractAndExpand(ReadOnlySpan<byte> dh, ReadOnlySpan<byte> enc, ReadOnlySpan<byte> recipient)
    {
        var suite = KemSuite();
        var prk = LabeledExtract(suite, [], "eae_prk"u8, dh);
        try
        {
            return LabeledExpand(suite, prk, "shared_secret"u8, [.. enc, .. recipient], SecretSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(prk);
        }
    }

    /// <summary>The key schedule in base mode (RFC 9180 §5.1): the AEAD's key and the nonce of the first, and only, message.</summary>
    internal static (byte[] Key, byte[] Nonce) KeySchedule(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> info, Aead aead)
    {
        var suite = HpkeSuite(aead);
        var pskIdHash = LabeledExtract(suite, [], "psk_id_hash"u8, []);
        var infoHash = LabeledExtract(suite, [], "info_hash"u8, info);

        // mode_base, then the two hashes
        byte[] context = [0x00, .. pskIdHash, .. infoHash];

        var secret = LabeledExtract(suite, sharedSecret, "secret"u8, []);
        try
        {
            return (
                LabeledExpand(suite, secret, "key"u8, context, aead.KeySize),
                LabeledExpand(suite, secret, "base_nonce"u8, context, NonceSize));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static byte[] LabeledExtract(ReadOnlySpan<byte> suite, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> label, ReadOnlySpan<byte> ikm)
    {
        byte[] labeled = [.. Version, .. suite, .. label, .. ikm];
        try
        {
            // HKDF-Extract with no salt is HMAC keyed with a hash-length string of zeros (RFC 5869 §2.2)
            return HKDF.Extract(HashAlgorithmName.SHA256, labeled, salt.IsEmpty ? null : salt.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(labeled);
        }
    }

    private static byte[] LabeledExpand(ReadOnlySpan<byte> suite, byte[] prk, ReadOnlySpan<byte> label, ReadOnlySpan<byte> info, int length)
    {
        Span<byte> size = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)length);

        byte[] labeled = [.. size, .. Version, .. suite, .. label, .. info];
        return HKDF.Expand(HashAlgorithmName.SHA256, prk, length, labeled);
    }

    private static byte[] KemSuite()
    {
        var suite = new byte[5];
        Encoding.ASCII.GetBytes("KEM", suite);
        BinaryPrimitives.WriteUInt16BigEndian(suite.AsSpan(3), KemId);
        return suite;
    }

    private static byte[] HpkeSuite(Aead aead)
    {
        var suite = new byte[10];
        Encoding.ASCII.GetBytes("HPKE", suite);
        BinaryPrimitives.WriteUInt16BigEndian(suite.AsSpan(4), KemId);
        BinaryPrimitives.WriteUInt16BigEndian(suite.AsSpan(6), KdfId);
        BinaryPrimitives.WriteUInt16BigEndian(suite.AsSpan(8), aead.Id);
        return suite;
    }

    private static byte[] PointOf(ECParameters parameters)
    {
        var point = new byte[PointSize];
        point[0] = 0x04;
        parameters.Q.X!.CopyTo(point, 1);
        parameters.Q.Y!.CopyTo(point, 33);
        return point;
    }

    /// <summary>The public key an uncompressed point is; importing validates that it is on the curve.</summary>
    private static ECDiffieHellman Import(ReadOnlySpan<byte> point)
    {
        if (point.Length != PointSize || point[0] != 0x04 || !IsOnCurve(point.Slice(1, 32), point.Slice(33, 32)))
        {
            throw new CryptographicException("The key is not an uncompressed P-256 point.");
        }

        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point.Slice(1, 32).ToArray(), Y = point.Slice(33, 32).ToArray() },
        });
    }

    /// <summary>
    /// Whether (x, y) satisfies y² = x³ − 3x + b over P-256's field: the check RFC 9180 §7.1.4 asks of a public key
    /// before it is used, made here so that a bad point is refused the same way on every platform.
    /// </summary>
    private static bool IsOnCurve(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y)
    {
        var px = new BigInteger(x, isUnsigned: true, isBigEndian: true);
        var py = new BigInteger(y, isUnsigned: true, isBigEndian: true);
        if (px >= FieldPrime || py >= FieldPrime)
        {
            return false;
        }

        var left = (py * py) % FieldPrime;
        var right = (((px * px * px) - (3 * px) + CurveB) % FieldPrime + FieldPrime) % FieldPrime;
        return left == right;
    }

    /// <summary>An AEAD of RFC 9180 §7.3 by its id and key length; the tests name AES-128-GCM for the RFC's vectors.</summary>
    internal readonly record struct Aead(ushort Id, int KeySize);
}
