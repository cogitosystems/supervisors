// Copied from cogitosystems/extensions@073cbdd897d9e285fccc9a834c6acdbaf13f5f6b,
// tests/Cogito.Extensions.Secrets.Tests/EncryptedFileSecretStoreTests.cs, with only its namespace changed
// (feature 0001, ADR-0004). The ADRs it names are cogito2's.

using System.Text;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// Covers every scenario in the feature spec's Acceptance Criteria against a
/// per-test temp directory. Each test opens a real <see cref="EncryptedFileSecretsStore"/>
/// over a temp path; the directory is deleted on teardown.
/// </summary>
public sealed class EncryptedFileSecretStoreTests : IDisposable
{
    private readonly string dir;
    private readonly string path;

    public EncryptedFileSecretStoreTests()
    {
        this.dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.dir);
        this.path = Path.Combine(this.dir, "secrets.dat");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.dir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp directory; not part of the assertion under test.
        }
    }

    private static byte[] Key(byte fill)
    {
        var key = new byte[32];
        Array.Fill(key, fill);
        return key;
    }

    // --- Round-trip across runs (happy) ---

    [Test]
    public async Task Secrets_written_by_one_run_are_readable_by_the_next()
    {
        var key = Key(0xA1);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("github-token", "ghp_abc");
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("github-token")).IsEqualTo("ghp_abc");
    }

    // --- Add then read (happy) ---

    [Test]
    public async Task Set_then_Get_returns_the_value_and_Names_contains_it()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x01));
        store.Set("api-key", "v1");

        await Assert.That(store.Get("api-key")).IsEqualTo("v1");
        await Assert.That(store.Names).Contains("api-key");
    }

    // --- Overwrite (happy) ---

    [Test]
    public async Task Set_overwrites_an_existing_secret_and_Names_holds_it_once()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x02));
        store.Set("api-key", "v1");
        store.Set("api-key", "v2");

        await Assert.That(store.Get("api-key")).IsEqualTo("v2");
        await Assert.That(store.Names.Count(n => n == "api-key")).IsEqualTo(1);
    }

    // --- Remove present (happy) ---

    [Test]
    public async Task Remove_deletes_a_present_secret_and_persists_the_change()
    {
        var key = Key(0x03);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("api-key", "v1");

            await Assert.That(store.Remove("api-key")).IsTrue();
            await Assert.That(store.Get("api-key")).IsNull();
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("api-key")).IsNull();
    }

    // --- Remove absent (sad) ---

    [Test]
    public async Task Remove_of_an_absent_secret_returns_false_and_leaves_the_file_unchanged()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x04));
        store.Set("present", "v1");
        var before = File.ReadAllBytes(this.path);

        await Assert.That(store.Remove("nope")).IsFalse();

        var after = File.ReadAllBytes(this.path);
        await Assert.That(after.SequenceEqual(before)).IsTrue();
    }

    // --- Wrong key (sad) ---

    [Test]
    public async Task Opening_with_the_wrong_key_throws_SecretStoreException()
    {
        using (var store = EncryptedFileSecretsStore.Open(this.path, Key(0x05)))
        {
            store.Set("token", "value");
        }

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, Key(0x99)))
            .Throws<SecretsStoreException>();
    }

    // --- Tampered ciphertext (sad) ---

    [Test]
    public async Task Flipping_a_ciphertext_byte_makes_Open_throw_SecretStoreException()
    {
        var key = Key(0x06);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("token", "value");
        }

        var bytes = File.ReadAllBytes(this.path);
        bytes[^1] ^= 0xFF; // last ciphertext byte
        File.WriteAllBytes(this.path, bytes);

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, key))
            .Throws<SecretsStoreException>();
    }

    // --- Tampered header / version byte (sad) ---

    [Test]
    public async Task Changing_the_version_byte_makes_Open_throw_SecretStoreException()
    {
        var key = Key(0x07);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("token", "value");
        }

        var bytes = File.ReadAllBytes(this.path);
        bytes[0] = 0x02; // version byte, authenticated as associated data
        File.WriteAllBytes(this.path, bytes);

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, key))
            .Throws<SecretsStoreException>();
    }

    // --- Truncated file (sad) ---

    [Test]
    public async Task A_file_shorter_than_the_header_makes_Open_throw_SecretStoreException()
    {
        File.WriteAllBytes(this.path, new byte[10]); // < 29-byte header

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, Key(0x08)))
            .Throws<SecretsStoreException>();
    }

    // --- First run (edge) ---

    [Test]
    public async Task Opening_a_missing_file_yields_an_empty_store_and_writes_nothing_until_first_Set()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x09));

        await Assert.That(store.Names).IsEmpty();
        await Assert.That(File.Exists(this.path)).IsFalse();

        store.Set("token", "value");
        await Assert.That(File.Exists(this.path)).IsTrue();
    }

    // --- On-disk format continuity: the harness private-key name round-trips (ADR-0009) ---

    [Test]
    public async Task A_secret_stored_under_the_harness_private_key_name_survives_a_reopen()
    {
        var key = Key(0xC0);
        const string name = "harness-private-key";
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set(name, "pkcs8-key-material-base64");
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get(name)).IsEqualTo("pkcs8-key-material-base64");
    }

    // --- No plaintext at rest (edge) ---

    [Test]
    public async Task Set_leaves_neither_the_secret_value_nor_the_key_in_the_file_bytes()
    {
        var key = Key(0x5A);
        const string sentinel = "SUPER-SECRET-VALUE";
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("token", sentinel);
        }

        var bytes = File.ReadAllBytes(this.path);
        await Assert.That(Contains(bytes, Encoding.UTF8.GetBytes(sentinel))).IsFalse();
        await Assert.That(Contains(bytes, key)).IsFalse();
    }

    // --- Invalid key length (edge) ---

    [Test]
    public async Task Opening_with_a_non_32_byte_key_throws_ArgumentException()
    {
        var shortKey = new byte[16];

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, shortKey))
            .Throws<ArgumentException>();
    }

    // --- Invalid name (edge) ---

    [Test]
    [Arguments("")]
    [Arguments(null)]
    public async Task Get_Set_Remove_with_a_null_or_empty_name_throw_ArgumentException(string? name)
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x0B));

        await Assert.That(() => store.Get(name!)).Throws<ArgumentException>();
        await Assert.That(() => store.Set(name!, "v")).Throws<ArgumentException>();
        await Assert.That(() => store.Remove(name!)).Throws<ArgumentException>();
    }

    // --- Persisted write is atomic (happy) ---

    [Test]
    public async Task Set_replaces_the_file_atomically_and_leaves_no_temp_residue()
    {
        var key = Key(0x10);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("k", "v1");
            store.Set("k", "v2");

            await Assert.That(File.Exists(this.TempPath)).IsFalse();
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v2");
    }

    // --- Failed persist preserves store and memory (sad) ---

    [Test]
    public async Task A_blocked_temp_write_leaves_both_memory_and_disk_on_the_previous_value()
    {
        var key = Key(0x11);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("k", "v1");

            using (this.BlockTempFile())
            {
                await Assert.That(() => store.Set("k", "v2")).Throws<SecretsStoreException>();
                await Assert.That(store.Get("k")).IsEqualTo("v1");
            }
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v1");
    }

    // --- Failed remove rolls back (sad) ---

    [Test]
    public async Task A_blocked_temp_write_rolls_a_failed_Remove_back_into_memory()
    {
        var key = Key(0x12);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("k", "v1");

            using (this.BlockTempFile())
            {
                await Assert.That(() => store.Remove("k")).Throws<SecretsStoreException>();
                await Assert.That(store.Get("k")).IsEqualTo("v1");
            }
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v1");
    }

    // --- Stale temp file from a crash is inert (edge) ---

    [Test]
    public async Task A_leftover_temp_file_is_ignored_on_open_and_replaced_by_the_next_write()
    {
        var key = Key(0x13);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("k", "v1");
        }

        // A crash mid-persist would leave a partial temp file behind.
        File.WriteAllBytes(this.TempPath, [0xDE, 0xAD, 0xBE, 0xEF]);

        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            await Assert.That(store.Get("k")).IsEqualTo("v1");

            store.Set("k", "v2");
            await Assert.That(File.Exists(this.TempPath)).IsFalse();
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v2");
    }

    // --- Second store on the same path is excluded (sad) ---

    [Test]
    public async Task Opening_a_store_that_is_already_open_throws_and_names_the_path()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x14));
        store.Set("k", "v1");

        var ex = await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, Key(0x14)))
            .Throws<SecretsStoreException>();

        await Assert.That(ex!.Message).Contains(this.path);

        // The first store is unaffected.
        await Assert.That(store.Get("k")).IsEqualTo("v1");
    }

    // --- Lock is released on dispose (happy) ---

    [Test]
    public async Task A_disposed_store_releases_its_lock_so_the_path_can_be_reopened()
    {
        var key = Key(0x15);
        var store = EncryptedFileSecretsStore.Open(this.path, key);
        store.Set("k", "v1");
        store.Dispose();

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v1");
    }

    // --- A failed open does not leak the lock (edge) ---

    [Test]
    public async Task An_open_that_fails_on_the_wrong_key_leaves_the_path_unlocked()
    {
        var key = Key(0x16);
        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            store.Set("k", "v1");
        }

        await Assert.That(() => EncryptedFileSecretsStore.Open(this.path, Key(0x99)))
            .Throws<SecretsStoreException>();

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        await Assert.That(reopened.Get("k")).IsEqualTo("v1");
    }

    // --- Concurrent access is safe (happy) ---

    [Test]
    public async Task Concurrent_readers_and_writers_leave_the_store_loadable_with_every_completed_write()
    {
        const int workers = 8;
        const int iterations = 25;
        var key = Key(0x17);

        using (var store = EncryptedFileSecretsStore.Open(this.path, key))
        {
            await Task.WhenAll(Enumerable.Range(0, workers).Select(w => Task.Run(() =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    // Overlapping names so workers contend on the same entries.
                    var shared = "shared-" + (i % 3);
                    store.Set(shared, $"w{w}-{i}");
                    store.Get(shared);
                    store.Names.ToArray();

                    var own = $"own-{w}-{i}";
                    store.Set(own, "temp");
                    store.Remove(own);
                }

                // The completed write each worker's result is asserted on.
                store.Set($"done-{w}", "yes");
            })));
        }

        using var reopened = EncryptedFileSecretsStore.Open(this.path, key);
        for (var w = 0; w < workers; w++)
        {
            await Assert.That(reopened.Get($"done-{w}")).IsEqualTo("yes");
        }
    }

    // --- Owner-only permissions (edge, Linux) ---

    [Test]
    public async Task The_store_and_its_lock_file_are_owner_only_on_linux()
    {
        if (!OperatingSystem.IsLinux())
        {
            return; // File modes are a Unix concept; the store's UnixCreateMode is a no-op on Windows.
        }

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x18));
        store.Set("k", "v1");

        await Assert.That(File.GetUnixFileMode(this.path)).IsEqualTo(ownerOnly);
        await Assert.That(File.GetUnixFileMode(this.LockPath)).IsEqualTo(ownerOnly);
    }

    // --- Use after dispose fails loudly (sad) ---

    [Test]
    public async Task Every_member_throws_ObjectDisposedException_after_dispose_and_Dispose_is_idempotent()
    {
        var store = EncryptedFileSecretsStore.Open(this.path, Key(0x19));
        store.Set("k", "v1");
        store.Dispose();

        await Assert.That(() => store.Get("k")).Throws<ObjectDisposedException>();
        await Assert.That(() => store.Set("k", "v2")).Throws<ObjectDisposedException>();
        await Assert.That(() => store.Remove("k")).Throws<ObjectDisposedException>();
        await Assert.That(() => _ = store.Names).Throws<ObjectDisposedException>();
        await Assert.That(() => store.Dispose()).ThrowsNothing();
    }

    // --- Names is a snapshot (edge) ---

    [Test]
    public async Task Names_is_a_snapshot_that_a_later_Set_does_not_disturb()
    {
        using var store = EncryptedFileSecretsStore.Open(this.path, Key(0x1A));
        store.Set("first", "v1");

        var names = store.Names;
        store.Set("second", "v2");

        await Assert.That(names.Count).IsEqualTo(1);
        await Assert.That(names.ToArray()).Contains("first");
        await Assert.That(store.Names.Count).IsEqualTo(2);
    }

    private string TempPath => Path.ChangeExtension(this.path, ".tmp");

    private string LockPath => Path.ChangeExtension(this.path, ".lock");

    /// <summary>
    /// Forces the store's next persist to fail by holding its temp path open exclusively, so the
    /// store's <c>FileMode.Create</c> hits a sharing violation.
    /// </summary>
    private FileStream BlockTempFile() =>
        new(this.TempPath, FileMode.Create, FileAccess.Write, FileShare.None);

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return false;
        }

        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }

        return false;
    }
}
