using System.Net;
using System.Text;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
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
    /// <summary>A weak host's id: the platform's routes take a supervisor's id as a GUID.</summary>
    private static readonly string WeakHost = Guid.NewGuid().ToString("N");

    // the protocol's vector token (1.11)
    private const string BareToken = "c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Test]
    public async Task ItSealsTheKeyMakesTheUserWritesTheUnitAndStartsTheServiceInThatOrder()
    {
        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(string.Join('\n', this.Host.Lines)).IsEqualTo(string.Join('\n',
        [
            "systemd-creds --version",
            "systemctl --version",
            "sudo --version",
            "visudo --version",
            "systemd-creds has-tpm2",
            $"systemd-creds encrypt --with-key=host+tpm2 --name=store-key - {CredentialPath}",
            $"chown root:root {CredentialPath}",
            $"chmod 600 {CredentialPath}",
            "id -u cogito-supervisor",
            "useradd --system --user-group --no-create-home --shell /usr/sbin/nologin cogito-supervisor",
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
        await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(this.Host.Files[UnitPath])
            .IsEqualTo(SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", this.Data, "cogito-supervisor", StoreKeySource.Systemd, "hardware"));
        await Assert.That(this.Host.Files[UnitPath]).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data {this.Data} --key-source systemd --key-protection hardware\n");
        await Assert.That(this.Host.Modes[UnitPath]).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        await Assert.That(this.Host.Users).Contains("cogito-supervisor");
        await Assert.That(this.Host.Files.ContainsKey(CredentialPath)).IsTrue();
    }

    // Scenario: A supervisor installed on a machine with a TPM reports hardware (feature 0024, ADR-0039)
    [Test]
    public async Task WithATpmItSealsWithTheTpmRecordsHardwareAndSaysTheTpmWasUsed()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host+tpm2 --name=store-key - {CredentialPath}");
        await Assert.That(this.Host.Files[UnitPath]).Contains("--key-source systemd --key-protection hardware\n");
        await Assert.That(this.Host.Lines.Single(line => line.StartsWith("systemd-run ", StringComparison.Ordinal))).EndsWith("--key-source systemd --key-protection hardware");
        await Assert.That(this.Output.ToString()).Contains("Installed cogito-supervisor.service");
        await Assert.That(this.Output.ToString()).Contains("sealed with this machine's TPM");
    }

    // Scenario: A supervisor installed on a machine without a TPM reports disk; feature 0025's Scenario: No TPM, systemd
    // named: sealed with the host secret
    [Test]
    public async Task WithoutATpmAndSystemdNamedItSealsWithTheHostSecretRecordsDiskAndSaysWhoeverHasTheDiskHasTheKey()
    {
        this.Host.HasTpm = false;

        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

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
        await this.InstallAsync(keySource: StoreKeySource.Systemd);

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
        await this.InstallAsync(key: ConnectionKey("the-one-installed"), keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true, keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true, keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(storeKeyFromStandardInput: true, keySource: StoreKeySource.Systemd);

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
    public async Task AUnitNameThatIsNotOneIsRefused(string name)
    {
        var exitCode = await this.InstallAsync(name: name);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("--unit must be");
        await Assert.That(this.Host.Commands).IsEmpty();
    }

    [Test]
    public async Task ASecondSupervisorHasItsOwnUnitUserCredentialAndFolder()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);
        var first = this.Host.Files[UnitPath];
        var edge = this.OtherData("edge-2");

        var exitCode = await this.InstallAsync(data: edge, key: ConnectionKey("the-second"), name: "edge-2", keySource: StoreKeySource.Systemd);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Files["/etc/systemd/system/cogito-edge-2.service"])
            .IsEqualTo(SystemdUnit.Render("edge-2", "/opt/cogito/supervisor/cogito-supervisor", edge, "cogito-edge-2", StoreKeySource.Systemd, "hardware"));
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

    // Feature 0059 (ADR-0074): a bare token installs the supervisor at the configured platform as the id it derives,
    // given with --key or pasted at the console, and is refused, unsaid, with no platform configured.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABareTokenInstallsTheSupervisorAtTheConfiguredPlatform(bool asked)
    {
        this.PlatformAddress = new Uri("https://api.cogito2.test/");
        if (asked)
        {
            this.Host.IsInputRedirected = false;
            this.Host.Input.Enqueue($"  {BareToken}  ");
        }

        var exitCode = await this.InstallAsync(key: asked ? null : BareToken, noKey: asked, keySource: StoreKeySource.Systemd);

        await Assert.That(exitCode).IsEqualTo(0).Because(this.Output.ToString());
        using var store = EncryptedFileSecretsStore.Open(this.StorePath, Convert.FromBase64String(this.Host.SealedInput!));
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo(global::Cogito.Supervisor.Connection.ConnectionKey.SupervisorIdOf(BareToken));
        await Assert.That(store.Get("supervisor-platform-url")).IsEqualTo("https://api.cogito2.test/");
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo(BareToken);
        await Assert.That(this.Output.ToString()).DoesNotContain(BareToken);
    }

    [Test]
    public async Task ABareTokenWithNoPlatformConfiguredIsRefusedBeforeAnythingIsMade()
    {
        var exitCode = await this.InstallAsync(key: BareToken);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("Connection:PlatformBaseUrl");
        await Assert.That(this.Output.ToString()).DoesNotContain(BareToken);
        await this.NothingWasInstalled();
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

        var exitCode = await this.InstallAsync(noKey: true, keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(noKey: true, storeKeyFromStandardInput: true, keySource: StoreKeySource.Systemd);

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

        var exitCode = await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsFalse();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl enable", StringComparison.Ordinal))).IsFalse();
    }

    // Feature 0030, Scenario: A machine with a TPM, no key source named: a weak host, its identity sealed with the TPM
    [Test]
    public async Task WithATpmAndNoKeySourceNamedItConnectsAWeakHostAndSealsItsIdentityWithTheTpm()
    {
        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(string.Join('\n', this.Host.Lines)).IsEqualTo(string.Join('\n',
        [
            "systemd-creds --version",
            "systemctl --version",
            "sudo --version",
            "visudo --version",
            "systemd-creds has-tpm2",
            $"systemd-creds encrypt --with-key=host+tpm2 --name=identity - {IdentityPath}",
            $"chown root:root {IdentityPath}",
            $"chmod 600 {IdentityPath}",
            "id -u cogito-supervisor",
            "useradd --system --user-group --no-create-home --shell /usr/sbin/nologin cogito-supervisor",
            $"chown root:root {Launcher}.new",
            $"visudo -cf {Sudoers}.new",
            $"chown root:root {Sudoers}.new",
            $"chown -R cogito-supervisor: {this.Data}",
            $"chmod 700 {this.Data}",
            "systemctl daemon-reload",
            $"systemd-run --quiet --pipe --wait --collect --uid=cogito-supervisor --gid=cogito-supervisor --property=LoadCredentialEncrypted=identity:{IdentityPath} -- /opt/cogito/supervisor/cogito-supervisor check --data {this.Data} --key-source cogito2",
            "systemctl enable --now cogito-supervisor",
        ]));

        // what was sealed is the identity the platform enrolled, as the service reads it from its credential
        var sealedIdentity = this.SealedIdentity();
        await Assert.That(sealedIdentity.Connection.NodeId).IsEqualTo(WeakHost);
        await Assert.That(this.Platform.Enrolled).IsEqualTo(sealedIdentity.Identity.PublicKeySpki);
        var privateKey = sealedIdentity.Identity.ExportPrivateKey();
        sealedIdentity.Identity.Dispose();

        // and it is nowhere else: no identity.json, and in no argument, file or output
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
        foreach (var file in Directory.GetFiles(this.Data, "*", SearchOption.AllDirectories))
        {
            await Assert.That(File.ReadAllText(file)).DoesNotContain(privateKey);
        }

        await Assert.That(this.Host.Lines.Any(line => line.Contains(privateKey, StringComparison.Ordinal))).IsFalse();
        await Assert.That(string.Concat(this.Host.Files.Values)).DoesNotContain(privateKey);
        await Assert.That(this.Output.ToString()).DoesNotContain(privateKey);
        await Assert.That(this.Host.Files.ContainsKey(CredentialPath)).IsFalse();

        // it enrols as the service would: kind local, bound to its machine, its key released by the platform
        var enrolment = this.Platform.EnrolmentBodies.Single();
        await Assert.That(enrolment.GetProperty("provider").GetString()).IsEqualTo("local");
        await Assert.That(enrolment.GetProperty("machine_bound").GetBoolean()).IsTrue();
        await Assert.That(enrolment.GetProperty("key_source").GetString()).IsEqualTo("cogito2");
        await Assert.That(enrolment.GetProperty("key_protection").GetString()).IsEqualTo("platform");

        var unit = this.Host.Files[UnitPath];
        await Assert.That(unit).IsEqualTo(SystemdUnit.Render("supervisor", "/opt/cogito/supervisor/cogito-supervisor", this.Data, "cogito-supervisor", StoreKeySource.Cogito2, null));
        await Assert.That(unit).Contains($"ExecStart=/opt/cogito/supervisor/cogito-supervisor --data {this.Data} --key-source cogito2\n");
        await Assert.That(unit).Contains($"LoadCredentialEncrypted=identity:{IdentityPath}\n");
        await Assert.That(unit).Contains("RestartPreventExitStatus=3 4 5\n");

        var said = this.Output.ToString();
        await Assert.That(said).Contains("its store key is released by Cogito² at every start, and disabling the supervisor in the web app stops it");
        await Assert.That(said).Contains("Its identity is sealed with this machine's TPM.");
        await Assert.That(said).Contains("can't start while the platform is unreachable, and is started again until it can");
        await Assert.That(said).Contains("install with --key-source systemd");
        await Assert.That(said).DoesNotContain("whoever has the disk");
        await Assert.That(said).DoesNotContain("identity.json");
    }

    // Feature 0030, Scenario: A machine without a TPM: the identity sealed with the host secret alone
    [Test]
    public async Task WithoutATpmItSealsTheIdentityWithTheHostSecretAndSaysWhoeverHasTheDiskCanAskForTheKey()
    {
        this.Host.HasTpm = false;

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host --name=identity - {IdentityPath}");
        await Assert.That(this.Host.Files[UnitPath]).Contains($"LoadCredentialEncrypted=identity:{IdentityPath}\n");
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
        this.SealedIdentity().Identity.Dispose();

        var said = this.Output.ToString();
        await Assert.That(said).Contains("released by Cogito² at every start");
        await Assert.That(said).Contains("its identity is sealed with a secret on the same disk, so whoever has the disk can ask for the store key until the supervisor is disabled");
        await Assert.That(said).DoesNotContain("sealed with this machine's TPM");
    }

    // Feature 0030, Scenario: cogito2 named is the default
    [Test]
    public async Task WithCogito2NamedItIsTheSameWeakHost()
    {
        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost), keySource: StoreKeySource.Cogito2);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host+tpm2 --name=identity - {IdentityPath}");
        await Assert.That(this.Host.Files.ContainsKey(CredentialPath)).IsFalse();
        await Assert.That(this.Host.Files[UnitPath]).Contains("--key-source cogito2\n");
    }

    // Feature 0030, Scenario: systemd named: the store key sealed as Feature 0024 has it, and no identity credential
    [Test]
    public async Task WithSystemdNamedItSealsTheStoreKeyAndMakesNoIdentityCredential()
    {
        await this.InstallAsync(keySource: StoreKeySource.Systemd);

        await Assert.That(this.Host.SealedInput).IsNotNull();
        await Assert.That(this.Host.Lines).Contains($"systemd-creds encrypt --with-key=host+tpm2 --name=store-key - {CredentialPath}");
        await Assert.That(this.Host.Files[UnitPath]).Contains("--key-source systemd --key-protection hardware\n");
        await Assert.That(this.Host.Files[UnitPath]).DoesNotContain("LoadCredentialEncrypted=identity");
        await Assert.That(this.Host.Files.ContainsKey(IdentityPath)).IsFalse();
        await Assert.That(this.Platform.Paths).IsEmpty();
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
    }

    // Feature 0030, Scenario: Sealing fails: the install fails, naming the step, and no unit is written
    [Test]
    public async Task AnIdentityThatCannotBeSealedFailsTheInstallNamingTheStepAndWritesNoUnit()
    {
        this.Host.Failing = "systemd-creds encrypt";

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(1);
        var said = this.Output.ToString();
        await Assert.That(said).Contains("its identity couldn't be sealed to this machine");
        await Assert.That(said).Contains($"'systemd-creds encrypt --with-key=host+tpm2 --name=identity - {IdentityPath}' failed with exit code 1");
        await Assert.That(said).Contains("no unit was written");
        await Assert.That(said).Contains("reissue one in the web app");
        await Assert.That(this.Host.Files.ContainsKey(UnitPath)).IsFalse();
        await Assert.That(this.Host.Users).IsEmpty();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("systemctl", StringComparison.Ordinal) && line != "systemctl --version")).IsFalse();
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
    }

    // An identity.json an earlier weak host left in the folder is sealed, when the key given is its own, and removed.
    [Test]
    public async Task AnIdentityJsonLeftInTheFolderIsSealedAndRemoved()
    {
        Directory.CreateDirectory(this.Data);
        var connection = global::Cogito.Supervisor.Connection.ConnectionKey.TryParse(ConnectionKey(WeakHost), null, out var parsed)
            ? parsed
            : throw new InvalidOperationException("Not a connection key.");
        using var earlier = IdentityKey.Create();
        IdentityFile.Write(this.Data, connection, earlier);

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
        var sealedIdentity = this.SealedIdentity();
        await Assert.That(sealedIdentity.Identity.PublicKeySpki).IsEqualTo(earlier.PublicKeySpki);
        await Assert.That(this.Platform.Enrolled).IsEqualTo(earlier.PublicKeySpki);
        sealedIdentity.Identity.Dispose();
    }

    // Feature 0025, Scenario Outline: The platform refuses at install
    [Test]
    [Arguments(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled", false, 3, "it is disabled")]
    [Arguments(HttpStatusCode.Conflict, ConnectionClient.KindProblemType, true, 4, "Add it to an environment of its own kind.")]
    [Arguments(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:deleted", false, 5, "it was deleted")]
    public async Task APlatformThatRefusesEndsTheInstallWithItsExitCodeAndNothingMade(HttpStatusCode status, string type, bool atEnrolment, int code, string detail)
    {
        if (atEnrolment)
        {
            // a supervisor of another kind is refused when it enrols, which the release asks it to first
            this.Platform.EnrolRefusal = () => FakePlatform.Problem(status, type, detail);
        }
        else
        {
            this.Platform.Refusal = () => FakePlatform.Problem(status, type);
        }

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(code);
        await Assert.That(this.Output.ToString()).Contains(detail);
        await Assert.That(this.Output.ToString()).Contains("No service was installed.");
        await this.NothingWasInstalled();
        await Assert.That(this.Host.Lines.Any(line => line.StartsWith("useradd", StringComparison.Ordinal) || line.StartsWith("id ", StringComparison.Ordinal))).IsFalse();
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
    }

    // Feature 0025, Scenario: The platform can't be reached at install; and a rerun into the same folder works.
    [Test]
    public async Task APlatformThatCannotBeReachedEndsTheInstallWithTwoAndARerunWorks()
    {
        this.Platform.Unreachable = int.MaxValue;

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("could not be reached");
        await this.NothingWasInstalled();
        await Assert.That(this.Host.Users).IsEmpty();
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();

        this.Platform.Unreachable = 0;
        await Assert.That(await this.InstallAsync(key: ConnectionKey(WeakHost))).IsEqualTo(0);
        await Assert.That(this.Host.Files[UnitPath]).Contains("--key-source cogito2\n");
    }

    // Feature 0025, Scenario: Its own store key with a weak host is refused
    [Test]
    [Arguments(null, "--key-source systemd")]
    [Arguments(StoreKeySource.Cogito2, "the store key is the platform's")]
    public async Task ItsOwnStoreKeyWithAWeakHostIsRefusedBeforeAnythingIsMade(StoreKeySource? named, string says)
    {
        this.Host.Input.Enqueue(Convert.ToBase64String(Key(0x4D)));

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost), storeKeyFromStandardInput: true, keySource: named);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("--store-key -");
        await Assert.That(this.Output.ToString()).Contains(says);
        await this.NothingWasInstalled();
        await Assert.That(this.Host.Users).IsEmpty();
        await Assert.That(this.Platform.Paths).IsEmpty();
        await Assert.That(Directory.Exists(this.Data)).IsFalse();
    }

    // Feature 0025, Scenario: A data folder made under another key
    [Test]
    public async Task AFolderMadeUnderAnotherKeyIsRefusedForAWeakHost()
    {
        Directory.CreateDirectory(this.Data);
        using (var store = EncryptedFileSecretsStore.Open(this.StorePath, Key(0x4D)))
        {
            store.Set("supervisor-private-key", "kept");
        }

        var exitCode = await this.InstallAsync(key: ConnectionKey(WeakHost));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.Output.ToString()).Contains("made for another key");
        await Assert.That(this.Output.ToString()).Contains("uninstall with --delete-data, or install into an empty folder");
        await this.NothingWasInstalled();
        await Assert.That(this.Host.Users).IsEmpty();
    }

    /// <summary>
    /// The identity piped to <c>systemd-creds encrypt</c>, read as the service reads it from the credential its unit
    /// decrypts into <c>$CREDENTIALS_DIRECTORY</c>.
    /// </summary>
    private (global::Cogito.Supervisor.Connection.ConnectionKey Connection, IdentityKey Identity) SealedIdentity()
    {
        var credentials = this.OtherData("credentials");
        Directory.CreateDirectory(credentials);
        File.WriteAllText(Path.Combine(credentials, "identity"), this.Host.SealedInput!);
        var read = IdentityFile.Read(this.Data, credentials)!.Value;
        File.Delete(Path.Combine(credentials, "identity"));
        return read.Source == IdentitySource.Credential
            ? (read.Connection, read.Identity)
            : throw new InvalidOperationException("The identity was not read from the credential.");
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
