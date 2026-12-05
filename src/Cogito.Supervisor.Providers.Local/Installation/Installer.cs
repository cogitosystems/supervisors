using System.Globalization;
using System.Security.Cryptography;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>
/// Installs a <c>local</c> supervisor as a Linux service, and removes it (ADR-0264): its own user, its connection saved
/// in its store, the store's key sealed by <c>systemd-creds</c> (with the TPM where there is one) and a hardened unit
/// that loads it. The key reaches <c>systemd-creds</c> on standard input and is written nowhere by this program. It also
/// places the launcher (the archive's Setup, ADR-0020) when there is none and the one sudoers rule naming it, and the
/// unit may reach root through them (ADR-0340, ADR-0341). Install is <c>local</c>'s own (#3, D5).
/// </summary>
internal sealed class Installer(IHostCommands host, TextWriter output)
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

    /// <summary>The Setup an official supervisor archive carries beside the supervisor (ADR-0020).</summary>
    private const string SetupBeside = "setup/Cogito2.Gateway.Setup";

    /// <summary>
    /// Where Setup keeps its state, a folder per harness whose gateway is installed (launcher contract <c>2.0</c>): a
    /// <c>setup.json</c> in any of them says a gateway is installed, whose Setup then owns the launcher (ADR-0340).
    /// </summary>
    private const string GatewayStates = "/etc/cogito/gateway";

    /// <summary>The folders a unit with <c>ProtectHome=yes</c> cannot see, and so cannot be started from.</summary>
    private static readonly string[] Homes = ["/home/", "/root/", "/run/user/"];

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
            return ex.ExitCode;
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

        var name = options.Name;
        if (!SystemdUnit.IsName(name))
        {
            throw Refuse("--name must be 1 to 32 of the characters a-z, 0-9 and '-'.");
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
            throw Refuse($"install needs systemd-creds on the path, to seal the store key: it comes with systemd {MinimumSystemd} or later.");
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

        var service = SystemdUnit.ServiceName(name);
        var unitPath = SystemdUnit.UnitPath(name);
        var credentialPath = SystemdUnit.CredentialPath(name);
        if (host.FileExists(unitPath) || host.FileExists(credentialPath))
        {
            var naming = name == SystemdUnit.DefaultName ? string.Empty : $" --name {name}";
            throw Refuse($"{service} is already installed. Remove it first with 'sudo ./supervisor.sh uninstall{naming}' (its data folder is kept), or install this one under another --name.");
        }

        // 1. The connection key, before anything is made.
        var connection = this.AcceptConnectionKey(options);

        // 2. The service's own user.
        if (!(await host.RunAsync("id", ["-u", service])).Succeeded)
        {
            await this.Run("useradd", ["--system", "--user-group", "--no-create-home", "--shell", "/usr/sbin/nologin", service]);
        }

        // 3. The store key: the person's own, from standard input, or a new one.
        var key = options.StoreKeyFromStandardInput ? this.StoreKeyFromStandardInput() : StoreKeys.New();

        // Whether systemd has a TPM to seal with, asked before sealing so that the seal, the unit and the closing message
        // all say the same (ADR-0039).
        var tpm = (await host.RunAsync("systemd-creds", ["has-tpm2"])).Succeeded;
        var protection = tpm ? KeyProtection.Hardware : KeyProtection.Disk;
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

        // 6. The launcher and the one sudoers rule naming it, before the preflight that runs them (ADR-0340).
        await this.LauncherAsync(binary);
        await this.SudoersRuleAsync(name);

        // 7. The unit, the folder given to the service's user, and the service started.
        host.WriteFile(unitPath, SystemdUnit.Render(name, binary, data, service, protection), UnitMode);
        await this.Run("chown", ["-R", $"{service}:", data]);
        await this.Run("chmod", ["700", data]);
        await this.Run("systemctl", ["daemon-reload"]);

        // 8. Its preflight (ADR-0332), run as the service runs, its own user with its sealed key, before the service
        // starts and takes the store's lock; what it finds is printed, and a failed check does not fail the install. Its
        // setup line says whether sudo runs the launcher.
        await this.CheckAsync(binary, data, service, credentialPath, protection);

        await this.Run("systemctl", ["enable", "--now", service]);

        // 9. What was done, and how strong the seal is, from the answer it was sealed by.
        output.WriteLine($"Installed {service}.service: supervisor {connection.NodeId}, connecting to {connection.PlatformBaseUrl}, as the user {service}, with its data in {data}.");
        output.WriteLine(tpm
            ? "Its store key is sealed with this machine's TPM."
            : "This machine has no TPM that systemd can use: the store key is sealed with a secret on the same disk, so whoever has the disk has the key.");
        output.WriteLine($"It is started, and starts with the machine. See it with 'systemctl status {service}'.");
        output.WriteLine($"It deploys this machine's harness with the provider local: {service} may run {Launcher.DefaultPath} as root, and nothing else ({SystemdUnit.SudoersPath(name)}).");
    }

    /// <summary>
    /// Refused before anything is made when this machine cannot run <c>local</c>: it needs <c>sudo</c>, <c>visudo</c>,
    /// <c>/etc/sudoers.d</c>, and a launcher, placed already or from the Setup an official archive carries beside the
    /// supervisor (ADR-0020).
    /// </summary>
    private async Task RequireLocalAsync(string binary)
    {
        if (!(await host.RunAsync("sudo", ["--version"])).Succeeded || !(await host.RunAsync("visudo", ["--version"])).Succeeded)
        {
            throw Refuse("install needs sudo and visudo: the supervisor reaches root through one sudoers rule naming Setup's launcher. Install sudo.");
        }

        if (!host.DirectoryExists(SystemdUnit.SudoersDirectory))
        {
            throw Refuse($"install needs {SystemdUnit.SudoersDirectory}, where its sudoers rule is written: this sudo reads no such folder.");
        }

        if (!host.FileExists(SetupBesideOf(binary)) && !host.FileExists(Launcher.DefaultPath))
        {
            throw Refuse(
                $"This archive carries no Setup, so it can't place the launcher. Install an official archive from downloads.cogito2.ai, or place Setup at {Launcher.DefaultPath} (root, 0755) and install again.");
        }
    }

    /// <summary>The archive's Setup, in <c>setup/</c> beside the supervisor's own binary.</summary>
    private static string SetupBesideOf(string binary) => $"{binary[..(binary.LastIndexOf('/') + 1)]}{SetupBeside}";

    /// <summary>
    /// The launcher, the archive's Setup copied to <c>/usr/local/sbin/cogito-gateway-setup</c>, root's and <c>0755</c>,
    /// written under another name and renamed; only when there is none, since one there was placed by hand or by an installed
    /// version, which outranks the archive (ADR-0282, ADR-0340, ADR-0020).
    /// </summary>
    private async Task LauncherAsync(string binary)
    {
        if (host.FileExists(Launcher.DefaultPath))
        {
            output.WriteLine($"{Launcher.DefaultPath} is there already, placed by hand or by an installed version, and is kept.");
            return;
        }

        var temporary = Launcher.DefaultPath + ".new";
        host.CopyFile(SetupBesideOf(binary), temporary, LauncherMode);
        await this.Run("chown", ["root:root", temporary]);
        host.MoveFile(temporary, Launcher.DefaultPath);
        output.WriteLine($"Placed {Launcher.DefaultPath}, the Setup this archive carries.");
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

        var name = options.Name;
        if (!SystemdUnit.IsName(name))
        {
            throw Refuse("--name must be 1 to 32 of the characters a-z, 0-9 and '-'.");
        }

        var service = SystemdUnit.ServiceName(name);
        var unitPath = SystemdUnit.UnitPath(name);
        var credentialPath = SystemdUnit.CredentialPath(name);
        var sudoersPath = SystemdUnit.SudoersPath(name);
        var hasUnit = host.FileExists(unitPath);
        var hasCredential = host.FileExists(credentialPath);
        var hasRule = host.FileExists(sudoersPath);
        if (!hasUnit && !hasCredential && !hasRule)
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

        await this.Run("systemctl", ["daemon-reload"]);
        output.WriteLine($"Removed {service}.service and its sealed store key.");

        // a local supervisor's rule goes with it; the launcher too, unless a gateway is installed, whose own Setup owns it
        // from then on (ADR-0340). The gateway itself is never touched.
        if (hasRule)
        {
            host.DeleteFile(sudoersPath);
            if (this.AnyGatewayInstalled())
            {
                output.WriteLine($"Removed {sudoersPath}. A gateway is installed here, so {Launcher.DefaultPath} and the gateway are kept.");
            }
            else
            {
                if (host.FileExists(Launcher.DefaultPath))
                {
                    host.DeleteFile(Launcher.DefaultPath);
                }

                output.WriteLine($"Removed {sudoersPath} and {Launcher.DefaultPath}.");
            }
        }

        if (!options.DeleteData)
        {
            output.WriteLine(data is null
                ? "Its data folder is kept."
                : $"Its data folder, {data}, is kept. Without the store key it opens nothing: delete it, or install again with the key the store was made with (--store-key -).");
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
    /// Runs <c>check</c> against the installed binary and data as the service would run (its user, its credential), and
    /// prints what it said. Nothing it answers stops the install: the platform decides whether the supervisor is given work.
    /// </summary>
    private async Task CheckAsync(string binary, string data, string service, string credentialPath, string protection)
    {
        var check = await host.RunAsync(
            "systemd-run",
            [
                "--quiet",
                "--pipe",
                "--wait",
                "--collect",
                $"--uid={service}",
                $"--gid={service}",
                $"--property=LoadCredentialEncrypted={SystemdCredentialStoreKey.CredentialName}:{credentialPath}",
                "--",
                binary,
                CheckCommand.Verb,
                "--data",
                data,
                "--key-source",
                "systemd",
                "--key-protection",
                protection,
            ]);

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
            throw Refuse($"{verb} needs sudo: it makes a user, seals the store key and writes a systemd unit. Run 'sudo ./supervisor.sh {verb} …'.");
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
            return ConnectionKey.TryParse(options.ConnectionKey, out var given)
                ? given
                : throw Refuse("That is not a connection key: copy it again from the web app.");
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
            if (ConnectionKey.TryParse(line, out var asked))
            {
                return asked;
            }

            output.WriteLine("That is not a connection key. Copy it again from the web app.");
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
                ? $"{data} already holds a secret store, and this key does not open it. Install with the key it was made with (--store-key -), or into an empty folder. No service was installed. ({ex.Message})"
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

    /// <summary>The key in hand, given to the store's composition as a source: a copy, since the composition zeroes what it reads.</summary>
    // whether Setup holds a gateway for any harness: /etc/cogito/gateway/*/setup.json
    private bool AnyGatewayInstalled() =>
        host.DirectoriesIn(GatewayStates).Any(folder => host.FileExists($"{folder.TrimEnd('/')}/setup.json"));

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
