using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>Per-test temp directory plus a real <see cref="EncryptedFileSecretsStore"/> over a fixed test key.</summary>
public abstract class EnrollmentTestBase : IDisposable
{
    /// <summary>The secret-store key name the tests persist a node private key under.</summary>
    protected const string IdentityKeyName = "harness-private-key";

    private readonly string dir;

    protected EnrollmentTestBase()
    {
        this.dir = Path.Combine(Path.GetTempPath(), "cogito-enrollment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.dir);
        this.StorePath = Path.Combine(this.dir, "node-secrets.dat");
    }

    protected string StorePath { get; }

    private static byte[] StoreKey()
    {
        var key = new byte[32];
        Array.Fill(key, (byte)0x2C);
        return key;
    }

    /// <summary>Opens the real encrypted store over the test path and key.</summary>
    protected EncryptedFileSecretsStore OpenStore() => EncryptedFileSecretsStore.Open(this.StorePath, StoreKey());

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.dir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }
}
