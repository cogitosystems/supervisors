using System.Buffers.Text;
using System.Text;
using Cogito.Supervisor.Host.Installation;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>An installer over a <see cref="FakeHost"/> and a real, temporary data folder.</summary>
public abstract class InstallerTestBase : IDisposable
{
    private protected const string UnitPath = "/etc/systemd/system/cogito-supervisor.service";

    private protected const string CredentialPath = "/etc/credstore.encrypted/cogito-supervisor-store-key";

    private protected const string Launcher = "/usr/local/sbin/cogito-gateway-setup";

    private protected const string Sudoers = "/etc/sudoers.d/cogito-supervisor";

    /// <summary>The Setup the supervisor archive carries beside it, which <c>local</c> installs as the launcher.</summary>
    private protected const string Setup = "/opt/cogito/supervisor/setup/Cogito2.Gateway.Setup";

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-" + Guid.NewGuid().ToString("N"));

    protected InstallerTestBase()
    {
        Directory.CreateDirectory(this.folder);

        // the archive's Setup beside the supervisor, and a sudo that reads /etc/sudoers.d: what local needs to install
        this.Host.Files[Setup] = "setup, 1.2.0";
        this.Host.Directories.Add("/etc/sudoers.d");
    }

    private protected FakeHost Host { get; } = new();

    private protected StringWriter Output { get; } = new();

    /// <summary>The data folder the tests install into. It does not exist until something makes it.</summary>
    protected string Data => Path.Combine(this.folder, "data");

    protected string StorePath => Path.Combine(this.Data, "secrets.dat");

    /// <summary>The files on the machine besides the archive's Setup, which every test starts with.</summary>
    private protected IEnumerable<string> Written => this.Host.Files.Keys.Where(path => path != Setup);

    /// <summary>A connection key as the web app shows one.</summary>
    protected static string ConnectionKey(string id = "5f0c7f2e-supervisor") =>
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
        string provider = "local",
        string? releases = null) =>
        new Installer(this.Host, this.Output).InstallAsync(
            new InstallOptions(data ?? this.Data, noKey ? null : key ?? ConnectionKey(), name, storeKeyFromStandardInput, provider, releases));

    private protected Task<int> UninstallAsync(string name = "supervisor", bool deleteData = false) =>
        new Installer(this.Host, this.Output).UninstallAsync(new UninstallOptions(name, deleteData));
}
