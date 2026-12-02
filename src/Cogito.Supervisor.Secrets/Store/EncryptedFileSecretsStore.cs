// Copied from cogitosystems/extensions@073cbdd897d9e285fccc9a834c6acdbaf13f5f6b,
// src/Cogito.Extensions.Secrets/EncryptedFileSecretsStore.cs, with only its namespace changed
// (feature 0001, ADR-0004). The ADRs it names are cogito2's.

using System.Security.Cryptography;
using System.Text.Json;

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// File-backed <see cref="ISecretsStore"/> that keeps secrets encrypted at rest with AES-256-GCM over the whole store.
/// Opened once at startup with an injected 32-byte key; reads are served from an in-memory map, and each mutation
/// re-encrypts and rewrites the file.
/// </summary>
/// <remarks>
/// Thread-safe: every member serializes on a private lock, which also serializes use of the underlying <see cref="AesGcm"/>.  
/// Single-writer: <see cref="Open"/> takes an OS-level exclusive lock on a sibling lock file (<c>secrets.dat</c> →
/// <c>secrets.lock</c>) and holds it until <see cref="Dispose"/>, so a second store over the same path fails fast
/// (ADR-0012). Crash-atomic: each mutation is written to a sibling temp file (<c>secrets.tmp</c>), flushed to disk, and
/// renamed over the store, so an interrupted write leaves the previous contents intact.
/// </remarks>
public sealed class EncryptedFileSecretsStore : ISecretsStore, IDisposable
{
    private const int KeySize = 32; // AES-256

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite; // 0600

    private readonly string path;
    private readonly byte[] key;
    private readonly AesGcm aead;
    private readonly Dictionary<string, string> map;
    private readonly FileStream lockFile;
    private readonly Lock gate = new();

    private bool disposed;

    private EncryptedFileSecretsStore(string path, byte[] key, FileStream lockFile, Dictionary<string, string> map)
    {
        this.path = path;
        this.key = key;
        this.aead = new AesGcm(key, SecretFileFormat.TagSize);
        this.lockFile = lockFile;
        this.map = map;
    }

    /// <summary>
    /// Opens the store at <paramref name="path"/>, decrypting it with <paramref name="key"/>. A missing file yields an empty
    /// store; an unreadable one throws <see cref="SecretsStoreException"/>. Takes an exclusive lock on the store path for the
    /// lifetime of the returned instance.
    /// </summary>
    /// <param name="path">
    /// Path to the encrypted file (e.g. <c>secrets.dat</c>). Its extension is replaced to name the sibling lock and temp
    /// files, so the path may not itself be a <c>.lock</c> or <c>.tmp</c> file.
    /// </param>
    /// <param name="key">The 32-byte AES-256 key. Its origin is out of scope.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="path"/> is a <c>.lock</c> or <c>.tmp</c> file, or <paramref name="key"/> is not exactly 32 bytes.
    /// </exception>
    /// <exception cref="SecretsStoreException">
    /// The store is already open elsewhere, or the file is tampered, truncated, or the key is wrong.
    /// </exception>
    public static EncryptedFileSecretsStore Open(string path, ReadOnlySpan<byte> key)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (Path.GetExtension(path) is ".lock" or ".tmp")
        {
            throw new ArgumentException($"Path '{path}' must not have a '.lock' or '.tmp' extension.", nameof(path));
        }

        if (key.Length != KeySize)
        {
            throw new ArgumentException($"Key must be exactly {KeySize} bytes, was {key.Length}.", nameof(key));
        }

        // Retain a private copy of the key so it can be explicitly zeroed on Dispose.
        var keyCopy = key.ToArray();
        var lockFile = AcquireLock(path);

        try
        {
            return new EncryptedFileSecretsStore(path, keyCopy, lockFile, LoadMap(path, keyCopy));
        }
        catch
        {
            // A failed open must never leave the path locked.
            lockFile.Dispose();
            CryptographicOperations.ZeroMemory(keyCopy);
            throw;
        }
    }

    /// <inheritdoc />
    public string? Get(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            return this.map.TryGetValue(name, out var value) ? value : null;
        }
    }

    /// <inheritdoc />
    public void Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);

            var existed = this.map.TryGetValue(name, out var previous);
            this.map[name] = value;

            try
            {
                this.Persist();
            }
            catch
            {
                // Keep memory in step with what is actually on disk.
                if (existed)
                {
                    this.map[name] = previous!;
                }
                else
                {
                    this.map.Remove(name);
                }

                throw;
            }
        }
    }

    /// <inheritdoc />
    public bool Remove(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);

            if (!this.map.Remove(name, out var previous))
            {
                return false;
            }

            try
            {
                this.Persist();
            }
            catch
            {
                this.map[name] = previous;
                throw;
            }

            return true;
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> Names
    {
        get
        {
            lock (this.gate)
            {
                ObjectDisposedException.ThrowIf(this.disposed, this);
                return this.map.Keys.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.aead.Dispose();
            CryptographicOperations.ZeroMemory(this.key);
            this.lockFile.Dispose();
        }
    }

    private static FileStream AcquireLock(string path)
    {
        try
        {
            return new FileStream(LockPath(path), CreateOptions(FileMode.OpenOrCreate, FileAccess.ReadWrite));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretsStoreException(
                $"The secret store at '{path}' could not be locked: it is already open in this or another process.", ex);
        }
    }

    private static string LockPath(string path) => Path.ChangeExtension(path, ".lock");

    private static string TempPath(string path) => Path.ChangeExtension(path, ".tmp");

    private static FileStreamOptions CreateOptions(FileMode mode, FileAccess access)
    {
        var options = new FileStreamOptions
        {
            Mode = mode,
            Access = access,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return options;
    }

    private static Dictionary<string, string> LoadMap(string path, byte[] key)
    {
        if (!File.Exists(path))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        using var aead = new AesGcm(key, SecretFileFormat.TagSize);
        var file = File.ReadAllBytes(path);
        var plaintext = SecretFileFormat.Decrypt(file, aead);

        try
        {
            var map = JsonSerializer.Deserialize(plaintext, SecretsStoreJsonContext.Default.DictionaryStringString);
            return map is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(map, StringComparer.Ordinal);
        }
        catch (JsonException ex)
        {
            throw new SecretsStoreException("Secret file decrypted but its contents are not valid JSON.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private void Persist()
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(this.map, SecretsStoreJsonContext.Default.DictionaryStringString);

        byte[] file;
        try
        {
            file = SecretFileFormat.Encrypt(plaintext, this.aead);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var temp = TempPath(this.path);

        try
        {
            using (var stream = new FileStream(temp, CreateOptions(FileMode.Create, FileAccess.Write)))
            {
                stream.Write(file);
                stream.Flush(flushToDisk: true);
            }

            // rename() on Unix, MoveFileEx(REPLACE_EXISTING) on Windows: atomic on the same volume.
            File.Move(temp, this.path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteTemp(temp);
            throw new SecretsStoreException(
                $"Failed to write the secret store at '{this.path}'; its previous contents are intact.", ex);
        }
    }

    private static void TryDeleteTemp(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: an orphaned temp file is inert and the next persist overwrites it.
        }
    }

    private static class SecretFileFormat
    {
        internal const byte Version = 0x01;
        internal const int NonceSize = 12;   // AES-GCM 96-bit nonce
        internal const int TagSize = 16;     // AES-GCM 128-bit tag
        internal const int HeaderSize = 1 + NonceSize + TagSize; // 29

        private const int VersionOffset = 0;
        private const int NonceOffset = 1;
        private const int TagOffset = NonceOffset + NonceSize; // 13
        private const int CiphertextOffset = HeaderSize;       // 29

        // Random 96-bit nonces stay below the birthday bound to roughly 2^32 encryptions under one key. One store
        // mutation is one encryption, so the budget is unreachable here; a consumer rewriting far more often must rotate.
        public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, AesGcm aead)
        {
            var file = new byte[HeaderSize + plaintext.Length];
            file[VersionOffset] = Version;

            var nonce = file.AsSpan(NonceOffset, NonceSize);
            var tag = file.AsSpan(TagOffset, TagSize);
            var ciphertext = file.AsSpan(CiphertextOffset, plaintext.Length);

            RandomNumberGenerator.Fill(nonce);
            aead.Encrypt(nonce, plaintext, ciphertext, tag, file.AsSpan(VersionOffset, 1));

            return file;
        }

        public static byte[] Decrypt(ReadOnlySpan<byte> file, AesGcm aead)
        {
            if (file.Length < HeaderSize)
            {
                throw new SecretsStoreException($"Secret file is truncated: {file.Length} bytes, need at least {HeaderSize}.");
            }

            if (file[VersionOffset] != Version)
            {
                throw new SecretsStoreException($"Unsupported secret file version 0x{file[VersionOffset]:X2}.");
            }

            var nonce = file.Slice(NonceOffset, NonceSize);
            var tag = file.Slice(TagOffset, TagSize);
            var ciphertext = file.Slice(CiphertextOffset);
            var plaintext = new byte[ciphertext.Length];

            try
            {
                aead.Decrypt(nonce, ciphertext, tag, plaintext, file.Slice(VersionOffset, 1));
            }
            catch (Exception ex) when (ex is CryptographicException or AuthenticationTagMismatchException)
            {
                throw new SecretsStoreException("Secret file failed authentication: it is tampered, corrupt, or the key is wrong.", ex);
            }

            return plaintext;
        }
    }
}
