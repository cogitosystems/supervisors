using System.Globalization;
using System.Security.Cryptography;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>
/// Installs a <c>local</c> supervisor as a Linux service, and removes it (ADR-0264): its own user, its connection saved
/// in its store, the store's key sealed by <c>systemd-creds</c> (with the TPM where there is one) and a hardened unit
/// that loads it. The key reaches <c>systemd-creds</c> on standard input and is written nowhere by this program. It also
/// places the launcher (<c>cogito-launcher</c>, the archive's own, ADR-0061) and the one sudoers rule naming it, and the
/// unit may reach root through them (ADR-0341). Install is <c>local</c>'s own (#3, D5).
/// <para>
/// By default, on every machine, it installs a weak host (ADR-0040, ADR-0045): the supervisor is connected at install, as
/// a gateway's <c>connect</c> connects it, so that the platform holds its store key and releases it at every start, and
/// its identity is sealed by <c>systemd-creds</c> instead of the key, with the TPM where there is one, and never written
/// in the clear. <c>--key-source systemd</c> seals the store key instead, for a machine that must start while the
/// platform is unreachable.
/// </para>
/// </summary>
/// <param name="platform">What a weak host's requests to the platform are sent with; by default the system's handler.</param>
/// <param name="retry">How long a platform that can't be reached is tried; by default <see cref="ReleasedStoreKey.DefaultRetry"/>.</param>
/// <param name="platformAddress">The address a bare token connects to: <c>Connection:PlatformBaseUrl</c> (ADR-0074), or none.</param>
internal sealed class Installer(IHostCommands host, TextWriter output, Func<HttpMessageHandler>? platform = null, TimeSpan? retry = null, Uri? platformAddress = null)
{
    /// <summary>The exit code for an install or uninstall that was refused before it changed anything it could not leave.</summary>
    public const int Refused = 2;

    /// <summary>The exit code for a command that failed part-way.</summary>
    public const int Failed = 1;

    private const int MinimumSystemd = 250;

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode UnitMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary><c>0755</c>: the launcher, which anyone may run and only root may change.</summary>
    private const UnixFileMode LauncherMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary><c>0440</c>: what sudo asks of a file in <c>/etc/sudoers.d</c>.</summary>
    private const UnixFileMode SudoersMode = UnixFileMode.UserRead | UnixFileMode.GroupRead;

    /// <summary>The launcher every <c>local</c> archive carries beside the supervisor (ADR-0061).</summary>
    private const string LauncherBeside = "cogito-launcher";

    /// <summary>
    /// Where Setup keeps its state, a folder per harness whose gateway is installed (launcher contract <c>2.0</c>): a
    /// <c>setup.json</c> in any of them says a gateway is installed, which keeps the launcher on uninstall.
    /// </summary>
    private const string GatewayStates = "/etc/cogito/gateway";

    /// <summary>What the launcher keeps: its resident Setup, and the record of its version, which a 0.1.x machine has not.</summary>
    private const string LauncherState = "/var/lib/cogito/launcher";

    private const string LauncherRecord = LauncherState + "/launcher.json";

    /// <summary>The folders a unit with <c>ProtectHome=yes</c> cannot see, and so cannot be started from.</summary>
    private static readonly string[] Homes = ["/home/", "/root/", "/run/user/"];

    private ITerminal? terminal;

    private bool terminalOpened;

    // the controllers this run enabled in /boot/firmware/cmdline.txt (ADR-0102), which need a reboot
    private IReadOnlyList<string>? edited;

    public async Task<int> InstallAsync(InstallOptions options)
    {
        try
        {
            await this.Install(options);
            return 0;
        }
        catch (InstallException ex)
        {
            output.WriteLine(ex.Message);
            if (this.edited is not null)
            {
                output.WriteLine($"{SandboxControllers.PiCommandLinePath} was changed and is kept: reboot this machine before a harness is deployed.");
            }

            return ex.ExitCode;
        }
        finally
        {
            this.terminal?.Dispose();
        }
    }

    public async Task<int> UninstallAsync(UninstallOptions options)
    {
        try
        {
            await this.Uninstall(options);
            return 0;
        }
        catch (InstallException ex)
        {
            output.WriteLine(ex.Message);
            return ex.ExitCode;
        }
    }

    private static InstallException Refuse(string message) => new(Refused, message);

    private static bool IsUnitSafe(string path) => !path.Any(character => char.IsWhiteSpace(character) || character is '"' or '\'' or '%' or '$');

    private async Task Install(InstallOptions options)
    {
        this.RequireLinuxAsRoot("install");

        var name = options.Unit;
        if (!SystemdUnit.IsName(name))
        {
            throw Refuse("--unit must be 1 to 32 of the characters a-z, 0-9 and '-'.");
        }

        if (string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            throw Refuse("install needs --data <folder>: where the supervisor keeps its secret store and logs.");
        }

        var data = Path.GetFullPath(options.DataDirectory);
        var binary = host.ProcessPath;
        if (!IsUnitSafe(data) || !IsUnitSafe(binary))
        {
            throw Refuse($"The data folder ({data}) and the supervisor's own path ({binary}) go into a systemd unit, and must hold no spaces, quotes, '%' or '$'.");
        }

        if (!(await host.RunAsync("systemd-creds", ["--version"])).Succeeded)
        {
            throw Refuse($"install needs systemd-creds on the path, to seal the supervisor's identity or its store key: it comes with systemd {MinimumSystemd} or later.");
        }

        var systemd = await this.SystemdVersion();
        if (systemd is null || systemd < MinimumSystemd)
        {
            throw Refuse(systemd is null
                ? $"install needs systemd {MinimumSystemd} or later, and 'systemctl --version' did not say which this is."
                : $"install needs systemd {MinimumSystemd} or later, and this is systemd {systemd}.");
        }

        if (Homes.FirstOrDefault(home => binary.StartsWith(home, StringComparison.Ordinal)) is { } home)
        {
            throw Refuse($"The supervisor is in {home}, which its service cannot see (ProtectHome=yes): move its folder elsewhere, for example to /opt/cogito/supervisor, and install from there.");
        }

        await this.RequireLocalAsync(binary);
        this.RequireSandboxControllers();

        var service = SystemdUnit.ServiceName(name);
        var unitPath = SystemdUnit.UnitPath(name);
        var credentialPath = SystemdUnit.CredentialPath(name);
        var identityPath = SystemdUnit.IdentityCredentialPath(name);
        if (host.FileExists(unitPath) || host.FileExists(credentialPath) || host.FileExists(identityPath))
        {
            var naming = name == SystemdUnit.DefaultName ? string.Empty : $" --name {name}";
            throw Refuse($"{service} is already installed. Remove it first with 'sudo ./supervisor.sh uninstall{naming}' (its data folder is kept), or install this one under another --name.");
        }

        // The key source: cogito2 on every machine unless systemd is named (FR1, ADR-0045). Whether systemd has a TPM to
        // seal with is asked before anything is made, so that the seal and the closing message say the same (ADR-0039):
        // what it seals is the store key with systemd, and the identity with cogito2.
        var source = options.KeySource ?? StoreKeySource.Cogito2;
        if (source == StoreKeySource.Cogito2 && options.StoreKeyFromStandardInput)
        {
            throw Refuse(options.KeySource is null
                ? "--store-key - gives the store a key of its own, and the supervisor is installed as a weak host, whose store key is the platform's, unless --key-source systemd is given. Pass --key-source systemd to give its own key, sealed to this machine."
                : "--store-key - gives the store a key of its own, and with --key-source cogito2 the store key is the platform's, released at every start.");
        }

        var tpm = (await host.RunAsync("systemd-creds", ["has-tpm2"])).Succeeded;

        // 1. The connection key, before anything is made.
        var connection = this.AcceptConnectionKey(options);

        string? protection = null;
        if (source == StoreKeySource.Cogito2)
        {
            // 2c. A weak host is connected now, as a gateway's connect does (ADR-0040): a key the platform refuses, or a
            // platform it can't reach, ends the install before a user, unit or rule is made. Its identity is handed back,
            // never written, and sealed to this machine (ADR-0045).
            var identity = this.ConnectWeakHost(data, connection);
            try
            {
                await this.SealIdentityAsync(identity, tpm, identityPath, name);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(identity);
            }

            // an identity.json an earlier install left in this folder, which the sealed identity replaces
            if (File.Exists(IdentityFile.PathIn(data)))
            {
                File.Delete(IdentityFile.PathIn(data));
            }
        }
        else
        {
            protection = tpm ? KeyProtection.Hardware : KeyProtection.Disk;
            await this.SealAsync(options, data, connection, tpm, credentialPath);
        }

        // 2. The service's own user, once the supervisor is connected or its key sealed.
        if (!(await host.RunAsync("id", ["-u", service])).Succeeded)
        {
            await this.Run("useradd", ["--system", "--user-group", "--no-create-home", "--shell", "/usr/sbin/nologin", service]);
        }

        // 6. The launcher and the one sudoers rule naming it, before the preflight that runs them (ADR-0061).
        await this.LauncherAsync(binary);
        await this.SudoersRuleAsync(name);

        // 7. The unit, the folder given to the service's user, and the service started.
        host.WriteFile(unitPath, SystemdUnit.Render(name, binary, data, service, source, protection, options.SupervisorName), UnitMode);
        await this.Run("chown", ["-R", $"{service}:", data]);
        await this.Run("chmod", ["700", data]);
        await this.Run("systemctl", ["daemon-reload"]);

        // 8. Its preflight (ADR-0332), run as the service runs, its own user with its key source, before the service
        // starts and takes the store's lock; what it finds is printed, and a failed check does not fail the install. Its
        // setup line says whether sudo runs the launcher.
        await this.CheckAsync(binary, data, service, source, source == StoreKeySource.Systemd ? credentialPath : identityPath, protection);

        await this.Run("systemctl", ["enable", "--now", service]);

        // 9. What was done, and how strong the key's protection is, from the answer it was chosen by.
        output.WriteLine($"Installed {service}.service: supervisor {connection.NodeId}, connecting to {connection.PlatformBaseUrl}, as the user {service}, with its data in {data}.");
        if (source == StoreKeySource.Cogito2)
        {
            // FR6: the key, and the identity, protected and how
            output.WriteLine("It is a weak host: its store key is released by Cogito² at every start, and disabling the supervisor in the web app stops it.");
            output.WriteLine(tpm
                ? "Its identity is sealed with this machine's TPM."
                : "This machine has no TPM that systemd can use: its identity is sealed with a secret on the same disk, so whoever has the disk can ask for the store key until the supervisor is disabled.");
            output.WriteLine("It can't start while the platform is unreachable, and is started again until it can. To start it while the platform is unreachable, install with --key-source systemd, which seals its store key to this machine instead.");
        }
        else
        {
            output.WriteLine(tpm
                ? "Its store key is sealed with this machine's TPM."
                : "This machine has no TPM that systemd can use: the store key is sealed with a secret on the same disk, so whoever has the disk has the key.");
        }

        output.WriteLine($"It is started, and starts with the machine. See it with 'systemctl status {service}'.");
        output.WriteLine($"It deploys this machine's harness with the provider local: {service} may run {Launcher.DefaultPath} as root, and nothing else ({SystemdUnit.SudoersPath(name)}).");

        // 10. A controller enabled in this run is enabled at the next boot (ADR-0102).
        if (this.edited is not null)
        {
            await this.AskToRebootAsync();
        }
    }

    // ADR-0101: refused before anything is made unless the machine has the cpu, memory and pids controllers, or the fix is
    // made now (ADR-0102). Setup holds the rule (cogito2 ADR-0695); this is its earlier warning.
    private void RequireSandboxControllers()
    {
        var controllers = this.ReadOrNull(SandboxControllers.ControllersPath) ?? throw Refuse(SandboxControllers.NoCgroupsV2);
        var missing = SandboxControllers.Missing(controllers);
        if (missing.Count == 0)
        {
            return;
        }

        var cmdline = this.ReadOrNull(SandboxControllers.CommandLinePath) ?? string.Empty;
        var model = (this.ReadOrNull(SandboxControllers.ModelPath) ?? string.Empty).TrimEnd('\0');
        var diagnosis = SandboxControllers.Diagnose(missing, cmdline, model);
        var piLine = SandboxControllers.IsPiFixable(missing, cmdline, model) && this.ReadOrNull(SandboxControllers.PiCommandLinePath) is { } contents
            ? SandboxControllers.ReadPiLine(contents)
            : null;
        if (piLine is null)
        {
            throw Refuse(diagnosis);
        }

        // edited, and the machine not yet rebooted
        if (missing.All(piLine.Enables))
        {
            throw Refuse($"{SandboxControllers.PiCommandLinePath} already enables the {SandboxControllers.List(missing)} {SandboxControllers.Controllers(missing)}: reboot, then install again.");
        }

        this.OfferPiFix(missing, piLine, diagnosis);
    }

    // ADR-0102: asked at the terminal, and made at once, written beside and renamed, the file as it was copied once
    private void OfferPiFix(IReadOnlyList<string> missing, PiCommandLine piLine, string diagnosis)
    {
        var path = SandboxControllers.PiCommandLinePath;
        var adding = missing.Where(controller => !piLine.Enables(controller)).ToList();
        var enable = SandboxControllers.Enables(adding);
        var terminal = this.Terminal()
            ?? throw Refuse($"{diagnosis}{System.Environment.NewLine}Run the install at a terminal to have the installer make this change.");

        terminal.Write($"{diagnosis}{System.Environment.NewLine}Add {enable} to {path} now? The machine must reboot before a harness is deployed. [y/N] ");
        if (!IsYes(terminal.ReadLine()))
        {
            throw Refuse(diagnosis);
        }

        var copy = path + ".before-cogito";
        var copied = false;
        try
        {
            if (!host.FileExists(copy))
            {
                host.CopyFile(path, copy, UnitMode);
                copied = true;
            }

            host.WriteFile(path + ".new", piLine.WithEnabled(adding), UnitMode);
            host.MoveFile(path + ".new", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallException(Failed, $"Couldn't change {path} ({ex.Message}), which is as it was. Nothing else was made.");
        }

        this.edited = adding;
        output.WriteLine(copied
            ? $"Added {enable} to {path} (it was copied to cmdline.txt.before-cogito)."
            : $"Added {enable} to {path} (the copy made before, cmdline.txt.before-cogito, is kept).");
    }

    // ADR-0102: after the closing summary, and only after an edit in this run
    private async Task AskToRebootAsync()
    {
        var terminal = this.Terminal();
        terminal?.Write("Reboot now, so that a harness can be deployed? [y/N] ");
        if (terminal is not null && IsYes(terminal.ReadLine()))
        {
            output.WriteLine("Rebooting.");
            var reboot = await host.RunAsync("systemctl", ["reboot"]);
            if (reboot.Succeeded)
            {
                return;
            }

            output.WriteLine($"'systemctl reboot' failed with exit code {reboot.ExitCode}: {reboot.Output}");
        }

        output.WriteLine("Reboot this machine before a harness is deployed: until then Setup refuses it.");
    }

    private static bool IsYes(string? answer) =>
        answer?.Trim() is { } given && (given.Equals("y", StringComparison.OrdinalIgnoreCase) || given.Equals("yes", StringComparison.OrdinalIgnoreCase));

    // the terminal, opened once, when first needed
    private ITerminal? Terminal()
    {
        if (!this.terminalOpened)
        {
            this.terminal = host.OpenTerminal();
            this.terminalOpened = true;
        }

        return this.terminal;
    }

    // a file's contents, or null when it isn't there or can't be read
    private string? ReadOrNull(string path)
    {
        if (!host.FileExists(path))
        {
            return null;
        }

        try
        {
            return host.ReadFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A weak host's connection (ADR-0040), made in process as a gateway's <c>connect</c> makes it: a new identity is
    /// enrolled with the connection key, the platform releases the store key to it, and the store is opened or made with
    /// the key, then closed; the key is zeroed. The identity is not written: its content is answered, for the installer to
    /// seal and zero (ADR-0045). A refusal ends the install with the release's exit code (3, 4 or 5), and a platform that
    /// can't be reached, or a store the key doesn't open, with 2.
    /// </summary>
    private byte[] ConnectWeakHost(string data, ConnectionKey connection)
    {
        var existed = File.Exists(StoreKeys.StorePath(data));
        Directory.CreateDirectory(data);

        // as the service will connect: kind local, bound to its machine, its key released by the platform (ADR-0038)
        var connector = LocalRegistration.Instance.Connector with
        {
            Host = HostReport.Current with { KeySource = "cogito2", KeyProtection = KeyProtection.Platform },
        };

        output.WriteLine($"Connecting supervisor {connection.NodeId} to {connection.PlatformBaseUrl}, to be released its store key …");
        byte[]? identity = null;
        using var released = new ReleasedStoreKey(
            connector, connection, () => null, NullLogger.Instance, platform, retry: retry, save: (accepted, key) => identity = IdentityFile.Serialize(accepted, key));
        try
        {
            SecretStoreComposition.Open(data, released).Dispose();

            // the identity an earlier install left in identity.json, when the key given is the one it holds
            return identity ?? IdentityFile.Serialize(released.Connection!, released.Identity!);
        }
        catch (RefusedStoreKeyException ex)
        {
            throw new InstallException(ex.ExitCode, $"{ex.Message} No service was installed.");
        }
        catch (StoreKeyException ex) when (existed && ex.InnerException is SecretsStoreException)
        {
            throw Refuse(
                $"{data} already holds a secret store, made for another key than the one the platform released: uninstall with --delete-data, or install into an empty folder. No service was installed. ({ex.Message})");
        }
        catch (StoreKeyException ex)
        {
            throw Refuse($"{ex.Message} No service was installed.");
        }
    }

    /// <summary>
    /// A weak host's identity sealed to this machine (FR2, ADR-0045): with its TPM and the host's secret where systemd has
    /// a TPM, with the host's secret alone where it hasn't, as the credential <c>identity</c>. It goes in on standard
    /// input. A seal that fails ends the install before the unit is written; the connection key it enrolled with is spent.
    /// </summary>
    private async Task SealIdentityAsync(byte[] identity, bool tpm, string identityPath, string name)
    {
        if (!host.DirectoryExists(SystemdUnit.CredentialDirectory))
        {
            host.CreateDirectory(SystemdUnit.CredentialDirectory, OwnerOnly);
        }

        string[] encrypt = ["encrypt", tpm ? "--with-key=host+tpm2" : "--with-key=host", $"--name={IdentityFile.CredentialName}", "-", identityPath];
        var sealedIdentity = await host.RunAsync("systemd-creds", encrypt, System.Text.Encoding.UTF8.GetString(identity));
        if (!sealedIdentity.Succeeded)
        {
            var naming = name == SystemdUnit.DefaultName ? string.Empty : $" --name {name}";
            throw new InstallException(
                Failed,
                $"The supervisor is connected, but its identity couldn't be sealed to this machine ('systemd-creds {string.Join(' ', encrypt)}' failed with exit code {sealedIdentity.ExitCode}: {sealedIdentity.Output}).{System.Environment.NewLine}Stopped there, and no unit was written. Its connection key is spent: reissue one in the web app, then 'sudo ./supervisor.sh uninstall{naming}' and install again with it.");
        }

        await this.Run("chown", ["root:root", identityPath]);
        await this.Run("chmod", ["600", identityPath]);
    }

    /// <summary>
    /// The store key of a supervisor that seals its own (ADR-0264): the person's own, from standard input, or a new one;
    /// the store opened with it holds the connection, and it is sealed to this machine, with its TPM where systemd has one.
    /// </summary>
    private async Task SealAsync(InstallOptions options, string data, ConnectionKey connection, bool tpm, string credentialPath)
    {
        // 3. The store key: the person's own, from standard input, or a new one.
        var key = options.StoreKeyFromStandardInput ? this.StoreKeyFromStandardInput() : StoreKeys.New();
        try
        {
            // 4. The store, opened with that key, holds the connection (ADR-0217).
            SaveConnection(data, key, connection);

            // 5. The key is sealed to this machine: with its TPM and the host's secret where systemd has a TPM, with the
            // host's secret alone where it hasn't. It goes in on standard input.
            if (!host.DirectoryExists(SystemdUnit.CredentialDirectory))
            {
                host.CreateDirectory(SystemdUnit.CredentialDirectory, OwnerOnly);
            }

            string[] encrypt = ["encrypt", tpm ? "--with-key=host+tpm2" : "--with-key=host", $"--name={SystemdCredentialStoreKey.CredentialName}", "-", credentialPath];
            if (tpm)
            {
                // A TPM systemd says it has and can't seal with is broken: the install says so, rather than fall back to
                // the disk unasked, and writes no unit.
                var sealedWithTpm = await host.RunAsync("systemd-creds", encrypt, Convert.ToBase64String(key));
                if (!sealedWithTpm.Succeeded)
                {
                    throw new InstallException(
                        Failed,
                        $"systemd says this machine has a TPM, but it couldn't seal the store key with it ('systemd-creds {string.Join(' ', encrypt)}' failed with exit code {sealedWithTpm.ExitCode}: {sealedWithTpm.Output}).{System.Environment.NewLine}Stopped there, and no unit was written. Fix or clear the TPM, then 'sudo ./supervisor.sh uninstall' (with the same --name), delete the data folder this install made, and install again.");
                }
            }
            else
            {
                await this.Run("systemd-creds", encrypt, Convert.ToBase64String(key));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        await this.Run("chown", ["root:root", credentialPath]);
        await this.Run("chmod", ["600", credentialPath]);
    }

    /// <summary>
    /// Refused before anything is made when this machine cannot run <c>local</c>: it needs <c>sudo</c>, <c>visudo</c>,
    /// <c>/etc/sudoers.d</c>, and the launcher the archive carries beside the supervisor (ADR-0061). A machine set up by
    /// local 0.1.x, whose gateways were installed through a gateway's Setup as the launcher, is reinstalled.
    /// </summary>
    private async Task RequireLocalAsync(string binary)
    {
        if (!(await host.RunAsync("sudo", ["--version"])).Succeeded || !(await host.RunAsync("visudo", ["--version"])).Succeeded)
        {
            throw Refuse("install needs sudo and visudo: the supervisor reaches root through one sudoers rule naming its launcher. Install sudo.");
        }

        if (!host.DirectoryExists(SystemdUnit.SudoersDirectory))
        {
            throw Refuse($"install needs {SystemdUnit.SudoersDirectory}, where its sudoers rule is written: this sudo reads no such folder.");
        }

        if (!host.FileExists(LauncherBesideOf(binary)))
        {
            throw Refuse(
                $"This archive carries no launcher ({LauncherBesideOf(binary)}), so it can't place one. Install an official archive from downloads.cogito2.ai, which carries {LauncherBeside} beside cogito-supervisor.");
        }

        // a gateway installed while a gateway's Setup was the launcher, which this launcher holds no Setup to answer for
        var harnesses = this.InstalledHarnesses();
        if (harnesses.Count > 0 && !host.FileExists(LauncherRecord))
        {
            throw Refuse(
                $"This machine was set up by local 0.1.x: harness{(harnesses.Count > 1 ? "es" : string.Empty)} {string.Join(", ", harnesses)} {(harnesses.Count > 1 ? "were" : "was")} installed through a gateway's Setup as the launcher, and {Launcher.DefaultPath} has no Setup to answer for {(harnesses.Count > 1 ? "them" : "it")}. Reinstall: remove each harness from this machine in the web app, without keeping its data (or 'sudo /usr/local/sbin/cogito-gateway-setup purge --harness <id>'), uninstall the old supervisor ('sudo ./supervisor.sh uninstall' from its folder), then install this one again. Nothing was changed.");
        }
    }

    /// <summary>The archive's launcher, beside the supervisor's own binary.</summary>
    private static string LauncherBesideOf(string binary) => $"{binary[..(binary.LastIndexOf('/') + 1)]}{LauncherBeside}";

    /// <summary>
    /// The launcher, the archive's <c>cogito-launcher</c> copied to <c>/usr/local/sbin/cogito-launcher</c>, root's and
    /// <c>0755</c>, written under another name and renamed; every time, replacing one placed before, since it is the
    /// supervisor's and moves with it (ADR-0061).
    /// </summary>
    private async Task LauncherAsync(string binary)
    {
        var temporary = Launcher.DefaultPath + ".new";
        host.CopyFile(LauncherBesideOf(binary), temporary, LauncherMode);
        await this.Run("chown", ["root:root", temporary]);
        host.MoveFile(temporary, Launcher.DefaultPath);
        output.WriteLine($"Placed {Launcher.DefaultPath}, the launcher this archive carries.");
    }

    /// <summary>
    /// <c>/etc/sudoers.d/cogito-&lt;name&gt;</c>, <c>0440</c>, holding the one rule: written under a name sudo skips (it
    /// holds a dot), checked with <c>visudo -cf</c>, then renamed (ADR-0340). A rule that does not check is removed, and
    /// the install stops before it starts the service.
    /// </summary>
    private async Task SudoersRuleAsync(string name)
    {
        var path = SystemdUnit.SudoersPath(name);
        var temporary = path + ".new";
        host.WriteFile(temporary, SystemdUnit.SudoersRule(name, Launcher.DefaultPath), SudoersMode);

        var checkedRule = await host.RunAsync("visudo", ["-cf", temporary]);
        if (!checkedRule.Succeeded)
        {
            host.DeleteFile(temporary);
            throw new InstallException(Failed, $"visudo refused the sudoers rule for {SystemdUnit.ServiceName(name)}: {checkedRule.Output}. Nothing was written to {path}.");
        }

        await this.Run("chown", ["root:root", temporary]);
        host.MoveFile(temporary, path);
    }

    private async Task Uninstall(UninstallOptions options)
    {
        this.RequireLinuxAsRoot("uninstall");

        var name = options.Unit;
        if (!SystemdUnit.IsName(name))
        {
            throw Refuse("--unit must be 1 to 32 of the characters a-z, 0-9 and '-'.");
        }

        var service = SystemdUnit.ServiceName(name);
        var unitPath = SystemdUnit.UnitPath(name);
        var credentialPath = SystemdUnit.CredentialPath(name);
        var identityPath = SystemdUnit.IdentityCredentialPath(name);
        var sudoersPath = SystemdUnit.SudoersPath(name);
        var hasUnit = host.FileExists(unitPath);
        var hasCredential = host.FileExists(credentialPath);
        var hasIdentity = host.FileExists(identityPath);
        var hasRule = host.FileExists(sudoersPath);
        if (!hasUnit && !hasCredential && !hasIdentity && !hasRule)
        {
            output.WriteLine($"{service} is not installed: there is nothing to remove.");
            return;
        }

        string? data = null;
        if (hasUnit)
        {
            data = SystemdUnit.DataDirectory(host.ReadFile(unitPath));
            await this.Run("systemctl", ["disable", "--now", service]);
            host.DeleteFile(unitPath);
        }

        if (hasCredential)
        {
            host.DeleteFile(credentialPath);
        }

        // FR7: a weak host's sealed identity goes with its unit (ADR-0045)
        if (hasIdentity)
        {
            host.DeleteFile(identityPath);
        }

        await this.Run("systemctl", ["daemon-reload"]);
        output.WriteLine((hasCredential, hasIdentity) switch
        {
            (true, true) => $"Removed {service}.service, its sealed store key and its sealed identity.",
            (true, false) => $"Removed {service}.service and its sealed store key.",
            (false, true) => $"Removed {service}.service and its sealed identity.",
            _ => $"Removed {service}.service.",
        });

        // a local supervisor's rule goes with it; the launcher and what it keeps too, unless a gateway is installed, which
        // its resident Setup answers for (ADR-0061). The gateway itself, and a gateway's Setup at
        // /usr/local/sbin/cogito-gateway-setup, are never touched.
        if (hasRule)
        {
            host.DeleteFile(sudoersPath);
            if (this.InstalledHarnesses().Count > 0)
            {
                output.WriteLine($"Removed {sudoersPath}. A gateway is installed here, so {Launcher.DefaultPath}, {LauncherState} and the gateway are kept.");
            }
            else
            {
                if (host.FileExists(Launcher.DefaultPath))
                {
                    host.DeleteFile(Launcher.DefaultPath);
                }

                if (host.DirectoryExists(LauncherState))
                {
                    host.DeleteDirectory(LauncherState);
                }

                output.WriteLine($"Removed {sudoersPath}, {Launcher.DefaultPath} and {LauncherState}.");
            }
        }

        if (!options.DeleteData)
        {
            // a weak host's key is the platform's (ADR-0040), and its identity went with its credential, or is in its
            // folder when it was installed before its identity was sealed (ADR-0045)
            output.WriteLine(data is null
                ? "Its data folder is kept."
                : hasIdentity || File.Exists(IdentityFile.PathIn(data))
                    ? $"Its data folder, {data}, is kept. It opens again only with a connection key for the same supervisor, whose store key the platform holds: delete it, or install again with a connection key reissued in the web app."
                    : $"Its data folder, {data}, is kept. Without the store key it opens nothing: delete it, or install again with the key the store was made with (--key-source systemd --store-key -).");
            return;
        }

        if (data is null)
        {
            output.WriteLine("Its unit was gone, so its data folder is not known and was not deleted.");
        }
        else if (host.DirectoryExists(data))
        {
            host.DeleteDirectory(data);
            output.WriteLine($"Deleted its data folder, {data}.");
        }
        else
        {
            output.WriteLine($"Its data folder, {data}, was already gone.");
        }
    }

    /// <summary>
    /// Runs <c>check</c> against the installed binary and data as the service would run (its user, its key source, and the
    /// credential its unit loads: the sealed store key, or a weak host's sealed identity), and prints what it said.
    /// Nothing it answers stops the install: the platform decides whether the supervisor is given work.
    /// </summary>
    private async Task CheckAsync(string binary, string data, string service, StoreKeySource source, string credentialPath, string? protection)
    {
        List<string> run = ["--quiet", "--pipe", "--wait", "--collect", $"--uid={service}", $"--gid={service}"];
        run.Add(source == StoreKeySource.Systemd
            ? $"--property=LoadCredentialEncrypted={SystemdCredentialStoreKey.CredentialName}:{credentialPath}"
            : $"--property=LoadCredentialEncrypted={IdentityFile.CredentialName}:{credentialPath}");

        run.AddRange(["--", binary, CheckCommand.Verb, "--data", data]);
        run.AddRange(source == StoreKeySource.Systemd
            ? ["--key-source", "systemd", "--key-protection", protection!]
            : ["--key-source", "cogito2"]);

        var check = await host.RunAsync("systemd-run", run);

        if (check.Output.Length > 0)
        {
            output.WriteLine(check.Output);
        }

        switch (check.ExitCode)
        {
            case CheckCommand.Passed:
                break;
            case CheckCommand.Failed:
                output.WriteLine("A check failed: the supervisor starts anyway, and is given no work while its latest preflight fails. Fix what it says, then press Check now in the web app, or restart the service.");
                break;
            default:
                output.WriteLine($"Its preflight could not be run (exit code {check.ExitCode}); the supervisor starts anyway, and reports its preflight once it runs.");
                break;
        }
    }

    private void RequireLinuxAsRoot(string verb)
    {
        if (!host.IsLinux)
        {
            throw Refuse($"{verb} is for Linux with systemd. Elsewhere, run the supervisor directly and name its key source with --key-source.");
        }

        if (!host.IsRoot)
        {
            throw Refuse($"{verb} needs sudo: it makes a user, seals a key to this machine and writes a systemd unit. Run 'sudo ./supervisor.sh {verb} …'.");
        }
    }

    /// <summary>The major version in the first line of <c>systemctl --version</c> (<c>systemd 257 (257.9-1)</c>).</summary>
    private async Task<int?> SystemdVersion()
    {
        var result = await host.RunAsync("systemctl", ["--version"]);
        var words = result.Output.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return result.Succeeded && words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : null;
    }

    /// <summary>The key given with <c>--key</c>, or one asked for at the console when there is a console to ask at.</summary>
    private ConnectionKey AcceptConnectionKey(InstallOptions options)
    {
        if (options.ConnectionKey is not null)
        {
            return ConnectionKey.TryParse(options.ConnectionKey, platformAddress, out var given, out var refusal)
                ? given
                : throw Refuse(refusal ?? "That is not a connection key: copy it again from the web app.");
        }

        if (host.IsInputRedirected || options.StoreKeyFromStandardInput)
        {
            throw Refuse("install needs the supervisor's connection key: pass it with --key <key>.");
        }

        output.WriteLine("Add a supervisor in the web app, then paste its connection key.");
        while (true)
        {
            output.Write("Connection key: ");
            var line = host.ReadLine() ?? throw Refuse("No connection key was given.");
            if (ConnectionKey.TryParse(line, platformAddress, out var asked, out var refusal))
            {
                return asked;
            }

            output.WriteLine(refusal ?? "That is not a connection key. Copy it again from the web app.");
        }
    }

    private byte[] StoreKeyFromStandardInput()
    {
        var line = host.ReadLine() ?? throw Refuse("--store-key - reads the store key from standard input, and nothing was there.");
        try
        {
            return StoreKeys.Parse(line, "standard input (--store-key -)");
        }
        catch (StoreKeyException ex)
        {
            throw Refuse(ex.Message);
        }
    }

    /// <summary>Opens the store in <paramref name="data"/> with <paramref name="key"/>, making it when there is none, and saves the connection.</summary>
    private static void SaveConnection(string data, byte[] key, ConnectionKey connection)
    {
        var existed = File.Exists(StoreKeys.StorePath(data));
        Directory.CreateDirectory(data);
        try
        {
            using var store = SecretStoreComposition.Open(data, new InstallersKey(key));
            SavedConnection.LoadOrSave(connection, store.Get, store.Set, SupervisorProgram.ConnectionPrefix);
        }
        catch (StoreKeyException ex)
        {
            throw Refuse(existed
                ? $"{data} already holds a secret store, and this key does not open it. Install with the key it was made with (--key-source systemd --store-key -), or into an empty folder. No service was installed. ({ex.Message})"
                : $"{ex.Message} No service was installed.");
        }
    }

    /// <summary>Runs a command that must succeed; its failure ends the install or uninstall with what it said.</summary>
    private async Task Run(string file, IReadOnlyList<string> arguments, string? standardInput = null)
    {
        var result = await host.RunAsync(file, arguments, standardInput);
        if (!result.Succeeded)
        {
            throw new InstallException(
                Failed,
                $"'{file} {string.Join(' ', arguments)}' failed with exit code {result.ExitCode}: {result.Output}{System.Environment.NewLine}Stopped there. 'sudo ./supervisor.sh uninstall' (with the same --name) removes what was made so far; a secret store this install made in the data folder has no key now, so delete that folder before installing again.");
        }
    }

    // the harnesses Setup holds a gateway for: /etc/cogito/gateway/*/setup.json
    private List<string> InstalledHarnesses() =>
        [.. host.DirectoriesIn(GatewayStates)
            .Where(folder => host.FileExists($"{folder.TrimEnd('/')}/setup.json"))
            .Select(folder => folder.TrimEnd('/')[(folder.TrimEnd('/').LastIndexOf('/') + 1)..])
            .Order(StringComparer.Ordinal)];

    /// <summary>The key in hand, given to the store's composition as a source: a copy, since the composition zeroes what it reads.</summary>
    private sealed class InstallersKey(byte[] key) : IStoreKeySource
    {
        public string Description => "the installer";

        public byte[] Read(string dataDirectory) => (byte[])key.Clone();
    }

    private sealed class InstallException(int exitCode, string message) : Exception(message)
    {
        public int ExitCode { get; } = exitCode;
    }
}
