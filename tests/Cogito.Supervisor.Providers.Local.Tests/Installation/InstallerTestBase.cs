using System.Buffers.Text;
using System.Text;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Providers.Local.Installation;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>
/// An installer over a <see cref="FakeHost"/> and a real, temporary data folder, and, for a weak host, a fake platform
/// that enrols the connection key and releases the store key (ADR-0040). A platform that can't be reached is given up
/// on at once.
/// </summary>
public abstract class InstallerTestBase : IDisposable
{
    private protected const string UnitPath = "/etc/systemd/system/cogito-supervisor.service";

    private protected const string CredentialPath = "/etc/credstore.encrypted/cogito-supervisor-store-key";

    /// <summary>A weak host's sealed identity (Feature 0030, ADR-0045).</summary>
    private protected const string IdentityPath = "/etc/credstore.encrypted/cogito-supervisor-identity";

    private protected const string Launcher = "/usr/local/sbin/cogito-launcher";

    private protected const string Sudoers = "/etc/sudoers.d/cogito-supervisor";

    /// <summary>The launcher the supervisor archive carries beside it, which <c>local</c> installs (feature 0040).</summary>
    private protected const string LauncherBeside = "/opt/cogito/supervisor/cogito-launcher";

    /// <summary>What the launcher keeps, its resident Setup's version recorded, once a bundle has been run through it.</summary>
    private protected const string LauncherRecord = "/var/lib/cogito/launcher/launcher.json";

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-" + Guid.NewGuid().ToString("N"));

    protected InstallerTestBase()
    {
        Directory.CreateDirectory(this.folder);

        // the archive's launcher beside the supervisor, and a sudo that reads /etc/sudoers.d: what local needs to install
        this.Host.Files[LauncherBeside] = "the launcher, 0.2.0";
        this.Host.Directories.Add("/etc/sudoers.d");
    }

    private protected FakeHost Host { get; } = new();

    private protected StringWriter Output { get; } = new();

    /// <summary>The platform a weak host is connected to at install: it takes the token every <see cref="ConnectionKey"/> carries.</summary>
    private protected FakePlatform Platform { get; } = new("supervisors") { Token = "enrol-once" };

    /// <summary>The data folder the tests install into. It does not exist until something makes it.</summary>
    protected string Data => Path.Combine(this.folder, "data");

    protected string StorePath => Path.Combine(this.Data, "secrets.dat");

    /// <summary>The files on the machine besides the archive's launcher, which every test starts with.</summary>
    private protected IEnumerable<string> Written => this.Host.Files.Keys.Where(path =>
        path != LauncherBeside && !path.StartsWith("/sys/", StringComparison.Ordinal) && !path.StartsWith("/proc/", StringComparison.Ordinal));

    /// <summary>
    /// A connection key as the web app shows one. Its id is a GUID by default, as the platform's routes take it, so that a
    /// weak host, <c>install</c>'s default (ADR-0045), connects.
    /// </summary>
    protected static string ConnectionKey(string id = "5f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f") =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"url":"https://api.cogito2.test/","id":"{{id}}","token":"enrol-once"}"""));

    protected static byte[] Key(byte fill)
    {
        var key = new byte[32];
        Array.Fill(key, fill);
        return key;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.folder))
            {
                Directory.Delete(this.folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Another data folder beside the first, for a second installation.</summary>
    protected string OtherData(string name) => Path.Combine(this.folder, name);

    /// <summary>
    /// Installs a supervisor with the provider <c>local</c>, on a machine that can run it: what <c>local</c> adds is
    /// tested in <c>LocalInstallTests</c>, and what is common to every install in <c>InstallTests</c>.
    /// </summary>
    private protected Task<int> InstallAsync(
        string? data = null,
        string? key = null,
        string name = "supervisor",
        bool storeKeyFromStandardInput = false,
        bool noKey = false,
        StoreKeySource? keySource = null) =>
        this.Installer().InstallAsync(
            new InstallOptions(data ?? this.Data, noKey ? null : key ?? ConnectionKey(), name, storeKeyFromStandardInput, keySource));

    private protected Task<int> UninstallAsync(string name = "supervisor", bool deleteData = false) =>
        this.Installer().UninstallAsync(new UninstallOptions(name, deleteData));

    /// <summary>The address a bare token connects to, as a variant's <c>Connection:PlatformBaseUrl</c> gives it (ADR-0074).</summary>
    private protected Uri? PlatformAddress { get; set; }

    private protected Installer Installer() => new(this.Host, this.Output, () => this.Platform, TimeSpan.Zero, this.PlatformAddress);
}
