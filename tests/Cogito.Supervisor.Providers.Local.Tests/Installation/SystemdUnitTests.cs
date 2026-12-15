using Cogito.Supervisor.Providers.Local.Installation;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>The unit an install writes (ADR-0264), and the names beside it.</summary>
public sealed class SystemdUnitTests
{
    [Test]
    public async Task TheUnitRunsTheSupervisorAsItsOwnUserWithItsKeyFromTheSealedCredential()
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Systemd, "hardware");

        const string Expected =
            "[Unit]\n" +
            "Description=Cogito² supervisor (supervisor)\n" +
            "After=network-online.target\n" +
            "Wants=network-online.target\n" +
            "\n" +
            "[Service]\n" +
            "User=cogito-supervisor\n" +
            "Environment=Deployment__unit=supervisor\n" +
            "ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/supervisor --key-source systemd --key-protection hardware\n" +
            "LoadCredentialEncrypted=store-key:/etc/credstore.encrypted/cogito-supervisor-store-key\n" +
            "Restart=on-failure\n" +
            "RestartSec=10\n" +
            "RestartPreventExitStatus=2 3 4 5\n" +
            "ProtectHome=yes\n" +
            "PrivateTmp=yes\n" +
            "ReadWritePaths=/var/lib/cogito/supervisor\n" +
            "\n" +
            "[Install]\n" +
            "WantedBy=multi-user.target\n";

        await Assert.That(unit).IsEqualTo(Expected);
    }

    // ADR-0341: a local supervisor reaches root through the launcher, so its unit leaves out the two lines that would stop
    // sudo and Setup; everything else stays.
    [Test]
    public async Task ALocalUnitMayReachRootThroughTheLauncherAndKeepsTheRest()
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Systemd, "hardware");

        await Assert.That(unit).Contains("ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/supervisor --key-source systemd --key-protection hardware\n");
        await Assert.That(unit).DoesNotContain("NoNewPrivileges");
        await Assert.That(unit).DoesNotContain("ProtectSystem");
        await Assert.That(unit).Contains("RestartPreventExitStatus=2 3 4 5\nProtectHome=yes\nPrivateTmp=yes\nReadWritePaths=/var/lib/cogito/supervisor\n");
        await Assert.That(unit).Contains("User=cogito-supervisor\n");
    }

    // ADR-0039: the unit records how its key was sealed, for the supervisor to report.
    [Test]
    [Arguments("hardware")]
    [Arguments("disk")]
    public async Task TheUnitRecordsHowItsKeyWasSealed(string protection)
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Systemd, protection);

        await Assert.That(unit).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/supervisor --key-source systemd --key-protection {protection}\n");
    }

    // Feature 0025, ADR-0040: a weak host records no protection, and is started again after a start that couldn't reach
    // the platform (2); a refusal (3, 4, 5) still keeps it down. Feature 0030, ADR-0045: it loads its sealed identity.
    [Test]
    public async Task AWeakHostsUnitNamesCogito2LoadsItsSealedIdentityAndIsRestartedOnTwo()
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Cogito2, null);

        const string Expected =
            "[Unit]\n" +
            "Description=Cogito² supervisor (supervisor)\n" +
            "After=network-online.target\n" +
            "Wants=network-online.target\n" +
            "\n" +
            "[Service]\n" +
            "User=cogito-supervisor\n" +
            "Environment=Deployment__unit=supervisor\n" +
            "ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/supervisor --key-source cogito2\n" +
            "LoadCredentialEncrypted=identity:/etc/credstore.encrypted/cogito-supervisor-identity\n" +
            "Restart=on-failure\n" +
            "RestartSec=10\n" +
            "RestartPreventExitStatus=3 4 5\n" +
            "ProtectHome=yes\n" +
            "PrivateTmp=yes\n" +
            "ReadWritePaths=/var/lib/cogito/supervisor\n" +
            "\n" +
            "[Install]\n" +
            "WantedBy=multi-user.target\n";

        await Assert.That(unit).IsEqualTo(Expected);
        await Assert.That(SystemdUnit.DataDirectory(unit)).IsEqualTo("/var/lib/cogito/supervisor");
    }

    // Feature 0048, F7: the supervisor's name is carried into the unit's command line, quoted as systemd reads it
    [Test]
    public async Task TheSupervisorsNameIsOnItsCommandLine()
    {
        var unit = SystemdUnit.Render("edge-2", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/edge-2", "cogito-edge-2", StoreKeySource.Cogito2, null, "Edge \"2\" 100% $HOME");

        await Assert.That(unit).Contains(
            "ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/edge-2 --key-source cogito2 --name \"Edge \\\"2\\\" 100%% $$HOME\"\n");
    }

    [Test]
    public async Task WithoutANameTheUnitCarriesNone()
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Cogito2, null);

        await Assert.That(unit).DoesNotContain("--name");
    }

    [Test]
    public async Task TheSudoersRuleNamesTheLauncherAlone()
    {
        await Assert.That(SystemdUnit.SudoersPath("supervisor")).IsEqualTo("/etc/sudoers.d/cogito-supervisor");
        await Assert.That(SystemdUnit.SudoersRule("supervisor", "/usr/local/sbin/cogito-gateway-setup"))
            .IsEqualTo("cogito-supervisor ALL=(root) NOPASSWD: /usr/local/sbin/cogito-gateway-setup\n");
    }

    [Test]
    public async Task ANamedInstallationHasItsOwnUnitUserAndCredential()
    {
        var unit = SystemdUnit.Render("edge-2", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/edge-2", "cogito-edge-2", StoreKeySource.Systemd, "disk");

        await Assert.That(SystemdUnit.ServiceName("edge-2")).IsEqualTo("cogito-edge-2");
        await Assert.That(SystemdUnit.UnitPath("edge-2")).IsEqualTo("/etc/systemd/system/cogito-edge-2.service");
        await Assert.That(SystemdUnit.CredentialPath("edge-2")).IsEqualTo("/etc/credstore.encrypted/cogito-edge-2-store-key");
        await Assert.That(SystemdUnit.IdentityCredentialPath("edge-2")).IsEqualTo("/etc/credstore.encrypted/cogito-edge-2-identity");
        await Assert.That(unit).Contains("Description=Cogito² supervisor (edge-2)\n");
        await Assert.That(unit).Contains("User=cogito-edge-2\n");
        // feature 0079 R6, ADR-0090: it reports the name --unit takes, not the service's
        await Assert.That(unit).Contains("Environment=Deployment__unit=edge-2\n");
        await Assert.That(unit).Contains("LoadCredentialEncrypted=store-key:/etc/credstore.encrypted/cogito-edge-2-store-key\n");
    }

    [Test]
    public async Task TheDataFolderIsReadBackFromTheUnit()
    {
        var unit = SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", "/var/lib/cogito/supervisor", "cogito-supervisor", StoreKeySource.Systemd, "hardware");

        await Assert.That(SystemdUnit.DataDirectory(unit)).IsEqualTo("/var/lib/cogito/supervisor");
        await Assert.That(SystemdUnit.DataDirectory("[Service]\nUser=someone\n")).IsNull();
    }

    [Test]
    [Arguments("supervisor", true)]
    [Arguments("edge-2", true)]
    [Arguments("a", true)]
    [Arguments("abcdefghijklmnopqrstuvwxyz012345", true)]
    [Arguments("abcdefghijklmnopqrstuvwxyz0123456", false)]
    [Arguments("", false)]
    [Arguments("Edge", false)]
    [Arguments("edge_2", false)]
    [Arguments("edge 2", false)]
    [Arguments("../etc", false)]
    [Arguments(null, false)]
    public async Task ANameIsOneToThirtyTwoLowerCaseLettersDigitsAndHyphens(string? name, bool valid)
    {
        await Assert.That(SystemdUnit.IsName(name)).IsEqualTo(valid);
    }
}
