using System.Text;
using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Providers.Local.Installation;

namespace Cogito.Supervisor.Providers.Local.Tests.Installation;

/// <summary>
/// <c>install</c> (R8, ADR-0264) against a fake machine: what it runs and in what order, what it refuses, and that the
/// store key is in no argument and no file. What systemd, a TPM and a real root do with it is the spec's manual
/// verification.
/// </summary>
public sealed class InstallTests : InstallerTestBase
{
    [Test]
    public async Task ItMakesTheUserSealsTheKeyWritesTheUnitAndStartsTheServiceInThatOrder()
    {
        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(string.Join('\n', this.Host.Lines)).IsEqualTo(string.Join('\n',
        [
            "systemd-creds --version",
            "systemctl --version",
            "sudo --version",
            "visudo --version",
            "id -u cogito-supervisor",
            "useradd --system --user-group --no-create-home --shell /usr/sbin/nologin cogito-supervisor",
            "systemd-creds has-tpm2",
            $"systemd-creds encrypt --with-key=host+tpm2 --name=store-key - {CredentialPath}",
            $"chown root:root {CredentialPath}",
            $"chmod 600 {CredentialPath}",
            $"chown root:root {Launcher}.new",
            $"visudo -cf {Sudoers}.new",
            $"chown root:root {Sudoers}.new",
            $"chown -R cogito-supervisor: {this.Data}",
            $"chmod 700 {this.Data}",
            "systemctl daemon-reload",
            $"systemd-run --quiet --pipe --wait --collect --uid=cogito-supervisor --gid=cogito-supervisor --property=LoadCredentialEncrypted=store-key:{CredentialPath} -- /opt/cogito/supervisor/cogito-supervisor check --data {this.Data} --key-source systemd --key-protection hardware",
            "systemctl enable --now cogito-supervisor",
        ]));
    }

    [Test]
    public async Task ItRunsTheCheckAsTheServiceWouldAndPrintsIt()
    {
        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).Contains("  passed  platform: The platform at https://api.cogito2.test/ answers.");
    }

    [Test]
    public async Task AFailedCheckIsPrintedAndDoesNotFailTheInstall()
    {
        this.Host.Check = new CommandResult(6, "  failed  setup: There is no launcher.");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).Contains("  failed  setup: ");
        await Assert.That(this.Output.ToString()).Contains("A check failed: the supervisor starts anyway");
        await Assert.That(this.Host.Lines).Contains("systemctl enable --now cogito-supervisor");
    }

    [Test]
    public async Task ACheckThatCannotRunDoesNotFailTheInstall()
    {
        this.Host.Check = new CommandResult(1, "Failed to start transient service unit.");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).Contains("could not be run (exit code 1)");
    }

    [Test]
    public async Task TheUnitRunsThisSupervisorOnItsDataFolderWithTheSystemdKeySource()
    {
        await this.InstallAsync();

        await Assert.That(this.Host.Files[UnitPath])
            .IsEqualTo(SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", this.Data, "cogito-supervisor", "hardware"));
        await Assert.That(this.Host.Files[UnitPath]).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data {this.Data} --key-source systemd --key-protection hardware\n");
        await Assert.That(this.Host.Modes[UnitPath]).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        await Assert.That(this.Host.Users).Contains("cogito-supervisor");
        await Assert.That(this.Host.Files.ContainsKey(CredentialPath)).IsTrue();
    }

    // Scenario: A supervisor installed on a machine with a TPM reports hardware (feature 0024, ADR-0039)
    [Test]
    public async Task WithATpmItSealsWithTheTpmRecordsHardwareAndSaysTheTpmWasUsed()
    {
        await this.InstallAsync();

        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host+tpm2 --name=store-key - {CredentialPath}");
        await Assert.That(this.Host.Files[UnitPath]).Contains("--key-source systemd --key-protection hardware\n");
        await Assert.That(this.Host.Lines.Single(line => line.StartsWith("systemd-run ", StringComparison.Ordinal))).EndsWith("--key-source systemd --key-protection hardware");
        await Assert.That(this.Output.ToString()).Contains("Installed cogito-supervisor.service");
        await Assert.That(this.Output.ToString()).Contains("sealed with this machine's TPM");
    }

    // Scenario: A supervisor installed on a machine without a TPM reports disk
    [Test]
    public async Task WithoutATpmItSealsWithTheHostSecretRecordsDiskAndSaysWhoeverHasTheDiskHasTheKey()
    {
        this.Host.HasTpm = false;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host --name=store-key - {CredentialPath}");
        await Assert.That(this.Host.Files[UnitPath]).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data {this.Data} --key-source systemd --key-protection disk\n");
        await Assert.That(this.Host.Lines.Single(line => line.StartsWith("systemd-run ", StringComparison.Ordinal))).EndsWith("--key-source systemd --key-protection disk");
        await Assert.That(this.Output.ToString()).Contains("sealed with a secret on the same disk, so whoever has the disk has the key");
        await Assert.That(this.Output.ToString()).DoesNotContain("sealed with this machine's TPM");
    }

    // Scenario: A TPM that is found but can't seal fails the install
    [Test]
    public async Task ATpmThatIsFoundButCannotSealFailsTheInstallAndWritesNoUnit()
    {
        this.Host.Failing = "systemd-creds encrypt --with-key=host+tpm2";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Output.ToString()).Contains("systemd says this machine has a TPM, but it couldn't seal the store key with it");
        await Assert.That(this.Output.ToString()).Contains("no unit was written");
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemd-creds encrypt --with-key=host ", StringComparison.Ordinal))).IsFalse();
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsFalse();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task TheStoreKeyGoesToSystemdCredsOnStandardInputAndIsInNoArgumentFileOrOutput()
    {
        await this.InstallAsync();

        var key = this.Host.SealedInput!;
        await Assert.That(Convert.FromBase64String(key).Length).IsEqualTo(32);

        foreach (var command in this.Host.Commands)
        {
            await Assert.That(command.Line).DoesNotContain(key);
        }

        await Assert.That(this.Host.Commands.Count(command => command.StandardInput is not null)).IsEqualTo(1);
        await Assert.That(string.Concat(this.Host.Files.Values)).DoesNotContain(key);
        await Assert.That(this.Output.ToString()).DoesNotContain(key);

        var raw = Convert.FromBase64String(key);
        foreach (var file in Directory.GetFiles(this.Data, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            await Assert.That(bytes.AsSpan().IndexOf(raw)).IsEqualTo(-1);
            await Assert.That(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(key))).IsEqualTo(-1);
        }
    }

    [Test]
    public async Task TheConnectionIsSavedInAStoreTheSealedKeyOpens()
    {
        await this.InstallAsync(key: ConnectionKey("the-one-installed"));

        using var store = EncryptedFileSecretsStore.Open(this.StorePath, Convert.FromBase64String(this.Host.SealedInput!));

        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("the-one-installed");
        await Assert.That(store.Get("supervisor-platform-url")).IsEqualTo("https://api.cogito2.test/");
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo("enrol-once");
    }

    [Test]
    public async Task ThePersonsOwnStoreKeyComesFromStandardInputAndOpensTheStore()
    {
        var own = Convert.ToBase64String(Key(0x4D));
        this.Host.Input.Enqueue(own + "  ");

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.SealedInput).IsEqualTo(own);
        foreach (var command in this.Host.Commands)
        {
            await Assert.That(command.Line).DoesNotContain(own);
        }

        using var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x4D));
        await Assert.That(store.Get("supervisor-node-id")).IsNotNull();
    }

    [Test]
    public async Task AnExistingStoreIsKeptWhenItsOwnKeyIsGiven()
    {
        Directory.CreateDirectory(this.Data);
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x4D)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        this.Host.Input.Enqueue(Convert.ToBase64String(Key(0x4D)));

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true);

        await Assert.That(exitCode).IsEqualTo(0);
        using var again = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x4D));
        await Assert.That(again.Get("supervisor-private-key")).IsEqualTo("kept");
        await Assert.That(again.Get("supervisor-node-id")).IsNotNull();
    }

    [Test]
    public async Task AnExistingStoreMadeWithAnotherKeyIsRefusedAndNothingIsInstalled()
    {
        Directory.CreateDirectory(this.Data);
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x4D)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        var before = File.ReadAllBytes(this.StorePath);

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("already holds a secret store");
        await Assert.That(this.Output.ToString()).Contains("--store-key -");
        await this.NothingWasInstalled();
        await Assert.That(File.ReadAllBytes(this.StorePath).SequenceEqual(before)).IsTrue();
    }

    [Test]
    [Arguments("certainly-not-one")]
    [Arguments(null)]
    public async Task AStoreKeyOnStandardInputThatIsNotAKeyIsRefusedWithoutBeingRepeated(string? piped)
    {
        if (piped is not null)
        {
            this.Host.Input.Enqueue(piped);
        }

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("standard input");
        await Assert.That(this.Output.ToString()).DoesNotContain("certainly-not-one");
        await this.NothingWasInstalled();
        await Assert.That(File.Exists(this.StorePath)).IsFalse();
    }

    [Test]
    public async Task WithoutRootItSaysItNeedsSudoAndRunsNothing()
    {
        this.Host.IsRoot = false;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs sudo");
        await Assert.That(this.Host.Commands).IsEmpty();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

    [Test]
    public async Task AnywhereButLinuxItIsRefused()
    {
        this.Host.IsLinux = false;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("is for Linux with systemd");
        await Assert.That(this.Host.Commands).IsEmpty();
    }

    [Test]
    public async Task WithoutSystemdCredsItIsRefused()
    {
        this.Host.HasSystemdCreds = false;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs systemd-creds on the path");
        await this.NothingWasInstalled();
    }

    [Test]
    [Arguments("systemd 249 (249.11-0ubuntu3.12)", "this is systemd 249")]
    [Arguments("something else entirely", "did not say which")]
    [Arguments(null, "did not say which")]
    public async Task ASystemdOlderThanTwoHundredAndFiftyIsRefused(string? systemd, string says)
    {
        this.Host.Systemd = systemd;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("needs systemd 250 or later");
        await Assert.That(this.Output.ToString()).Contains(says);
        await this.NothingWasInstalled();
    }

    [Test]
    public async Task SystemdTwoHundredAndFiftyIsEnough()
    {
        this.Host.Systemd = "systemd 250 (250.4-1)";

        await Assert.That(await this.InstallAsync()).IsEqualTo(0);
    }

    [Test]
    [Arguments(UnitPath)]
    [Arguments(CredentialPath)]
    public async Task AnInstallationOfThatNameIsRefusedNamingUninstall(string existing)
    {
        this.Host.Files[existing] = "already here";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("cogito-supervisor is already installed");
        await Assert.That(this.Output.ToString()).Contains("supervisor.sh uninstall");
        await Assert.That(this.Host.Files[existing]).IsEqualTo("already here");
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("systemd-creds encrypt", StringComparison.Ordinal))).IsFalse();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

    [Test]
    [Arguments("Edge")]
    [Arguments("edge_2")]
    [Arguments("")]
    [Arguments("abcdefghijklmnopqrstuvwxyz0123456")]
    public async Task ANameThatIsNotOneIsRefused(string name)
    {
        var exitCode = await this.InstallAsync(name: name);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("--name must be");
        await Assert.That(this.Host.Commands).IsEmpty();
    }

    [Test]
    public async Task ASecondSupervisorHasItsOwnUnitUserCredentialAndFolder()
    {
        await this.InstallAsync();
        var first = this.Host.Files[UnitPath];
        var edge = this.OtherData("edge-2");

        var exitCode = await this.InstallAsync(data: edge, key: ConnectionKey("the-second"), name: "edge-2");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files["/etc/systemd/system/cogito-edge-2.service"])
            .IsEqualTo(SystemdUnit.Render("edge-2", "/opt/cogito/supervisor/cogito-supervisor", edge, "cogito-edge-2", "hardware"));
        await Assert.That(this.Host.Files.ContainsKey("/etc/credstore.encrypted/cogito-edge-2-store-key")).IsTrue();
        await Assert.That(this.Host.Users).Contains("cogito-edge-2");
        await Assert.That(this.Host.Lines).Contains("systemctl enable --now cogito-edge-2");
        await Assert.That(this.Host.Lines).Contains($"chown -R cogito-edge-2: {edge}");
        await Assert.That(File.Exists(Path.Combine(edge, "secrets.dat"))).IsTrue();
        await Assert.That(this.Host.Files[UnitPath]).IsEqualTo(first);
    }

    [Test]
    public async Task AUserThatAlreadyExistsIsNotMadeAgain()
    {
        this.Host.Users.Add("cogito-supervisor");

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task SomethingThatIsNotAConnectionKeyIsRefusedBeforeAnythingIsMade()
    {
        var exitCode = await this.InstallAsync(key: "not-a-connection-key");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("That is not a connection key");
        await this.NothingWasInstalled();
        await Assert.That(this.Host.Users).IsEmpty();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

    [Test]
    public async Task WithNoConnectionKeyAndNoConsoleItSaysToPassOne()
    {
        var exitCode = await this.InstallAsync(noKey: true);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("pass it with --key");
        await Assert.That(this.Host.Users).IsEmpty();
    }

    [Test]
    public async Task WithNoConnectionKeyItAsksAtTheConsoleUntilItIsGivenOne()
    {
        this.Host.IsInputRedirected = false;
        this.Host.Input.Enqueue("not-a-connection-key");
        this.Host.Input.Enqueue(ConnectionKey("asked-for"));

        var exitCode = await this.InstallAsync(noKey: true);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Output.ToString()).Contains("Connection key: ");
        using var store = EncryptedFileSecretsStore.Open(this.StorePath, Convert.FromBase64String(this.Host.SealedInput!));
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("asked-for");
    }

    [Test]
    public async Task TheConsoleCannotGiveBothKeys()
    {
        this.Host.IsInputRedirected = false;
        this.Host.Input.Enqueue(Convert.ToBase64String(Key(0x4D)));

        var exitCode = await this.InstallAsync(noKey: true, storeKeyFromStandardInput: true);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("pass it with --key");
    }

    [Test]
    public async Task WithNoDataFolderItIsRefused()
    {
        var exitCode = await new Installer(this.Host, this.Output).InstallAsync(new InstallOptions(null, ConnectionKey(), "supervisor", false));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("--data <folder>");
        await Assert.That(this.Host.Commands).IsEmpty();
    }

    [Test]
    [Arguments("/home/ada/supervisor/cogito-supervisor", "/home/")]
    [Arguments("/root/supervisor/cogito-supervisor", "/root/")]
    public async Task ASupervisorItsServiceCouldNotSeeIsRefused(string binary, string home)
    {
        this.Host.ProcessPath = binary;

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains($"The supervisor is in {home}");
        await this.NothingWasInstalled();
    }

    [Test]
    public async Task APathThatWouldBreakTheUnitIsRefused()
    {
        var exitCode = await this.InstallAsync(data: this.OtherData("my data"));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("must hold no spaces");
        await Assert.That(this.Host.Commands).IsEmpty();
    }

    [Test]
    public async Task ACommandThatFailsStopsTheInstallWithWhatItSaid()
    {
        this.Host.Failing = "systemctl enable";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Output.ToString()).Contains("'systemctl enable --now cogito-supervisor' failed with exit code 1: it did not work");
        await Assert.That(this.Output.ToString()).Contains("supervisor.sh uninstall");
        await Assert.That(this.Output.ToString()).DoesNotContain("Installed cogito-supervisor.service");
    }

    [Test]
    public async Task ASealThatFailsWritesNoUnit()
    {
        this.Host.Failing = "systemd-creds encrypt";

        var exitCode = await this.InstallAsync();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsFalse();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>No credential, no unit, and no service enabled.</summary>
    private async Task NothingWasInstalled()
    {
        await Assert.That(this.Written).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line =>
            line.StartsWith("systemd-creds encrypt", StringComparison.Ordinal) ||
            line.StartsWith("systemctl daemon-reload", StringComparison.Ordinal) ||
            line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }
}
