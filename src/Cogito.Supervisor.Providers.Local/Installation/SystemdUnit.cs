using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>
/// The names and the unit of an installed supervisor (ADR-0264): the service <c>cogito-&lt;name&gt;</c>, its user of the
/// same name, and its store key sealed as a systemd credential, or released by Cogito² at every start (ADR-0040), when
/// its identity is the credential sealed instead (ADR-0045). Neither key is in any of them.
/// </summary>
internal static partial class SystemdUnit
{
    public const string DefaultName = "supervisor";

    private const string DataLine = "ReadWritePaths=";

    /// <summary>Whether <paramref name="name"/> can name an installation: <c>[a-z0-9-]{1,32}</c>.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>The service's name, and its user's.</summary>
    public static string ServiceName(string name) => $"cogito-{name}";

    public static string UnitPath(string name) => $"/etc/systemd/system/{ServiceName(name)}.service";

    public static string CredentialPath(string name) => $"{CredentialDirectory}/{ServiceName(name)}-store-key";

    public static string CredentialDirectory => "/etc/credstore.encrypted";

    /// <summary>A weak host's sealed identity (Feature 0030, ADR-0045): <c>/etc/credstore.encrypted/cogito-&lt;name&gt;-identity</c>.</summary>
    public static string IdentityCredentialPath(string name) => $"{CredentialDirectory}/{ServiceName(name)}-identity";

    /// <summary>Where a <c>local</c> supervisor's one sudoers rule is written (ADR-0340).</summary>
    public static string SudoersDirectory => "/etc/sudoers.d";

    /// <summary>The sudoers rule's file: named without a dot, which sudo would skip.</summary>
    public static string SudoersPath(string name) => $"{SudoersDirectory}/{ServiceName(name)}";

    /// <summary>The one rule (ADR-0278, ADR-0340): the supervisor's user may run the launcher as root, and nothing else.</summary>
    public static string SudoersRule(string name, string launcher) => $"{ServiceName(name)} ALL=(root) NOPASSWD: {launcher}\n";

    /// <summary>
    /// The unit: the supervisor as its own user, never restarted on the exit codes that say a person must act, and
    /// confined to its data folder. A <c>local</c> supervisor reaches root through the launcher alone, so its unit leaves
    /// out <c>NoNewPrivileges</c>, which would stop <c>sudo</c>, and <c>ProtectSystem</c>, which would stop Setup writing
    /// the system under it (ADR-0341). It tells the supervisor its installation's name, which it reports as where it is
    /// deployed, <c>unit</c> (feature 0079 R6, ADR-0090): the name <c>--unit</c> takes, not the service's.
    /// <para>
    /// With <see cref="StoreKeySource.Systemd"/> its store key is loaded from the sealed credential, it records how the key
    /// was sealed, <paramref name="protection"/> (<c>hardware</c> or <c>disk</c>), for the supervisor to report
    /// (ADR-0039), and it is not restarted on 2 (no store key), 3 (refused until allowed), 4 (wrong kind) or 5 (refused
    /// for good). With <see cref="StoreKeySource.Cogito2"/>, a weak host (ADR-0040), it loads its sealed identity, the
    /// credential <c>identity</c> (ADR-0045), there is no protection to record (the source reports <c>platform</c>
    /// itself), and 2, a platform it couldn't reach, is restarted, so that a weak host started while the network is down
    /// connects once it is back.
    /// </para>
    /// </summary>
    public static string Render(string name, string binaryPath, string dataDirectory, string user, StoreKeySource source, string? protection, string? supervisorName = null)
    {
        var (start, credential, prevented) = source switch
        {
            StoreKeySource.Systemd => (
                $"--key-source systemd --key-protection {protection}",
                $"LoadCredentialEncrypted=store-key:{CredentialPath(name)}\n",
                "2 3 4 5"),
            StoreKeySource.Cogito2 => (
                "--key-source cogito2",
                $"LoadCredentialEncrypted={IdentityFile.CredentialName}:{IdentityCredentialPath(name)}\n",
                "3 4 5"),
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "A unit is installed with the key source systemd or cogito2."),
        };

        return $"""
            [Unit]
            Description=Cogito² supervisor ({name})
            After=network-online.target
            Wants=network-online.target

            [Service]
            User={user}
            Environment=Deployment__unit={name}
            ExecStart={binaryPath} --data {dataDirectory} {start}{(supervisorName is null ? string.Empty : $" --name {Quoted(supervisorName)}")}
            {credential}Restart=on-failure
            RestartSec=10
            RestartPreventExitStatus={prevented}
            ProtectHome=yes
            PrivateTmp=yes
            {DataLine}{dataDirectory}

            [Install]
            WantedBy=multi-user.target

            """.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// One argument of <c>ExecStart</c>, double-quoted as systemd reads it: <c>\</c> and <c>"</c> escaped, and the
    /// specifier and variable signs <c>%</c> and <c>$</c> doubled, so that a name is passed as it was given (ADR-0067).
    /// </summary>
    public static string Quoted(string value) =>
        $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("$", "$$")}\"";

    /// <summary>The data folder a unit was written for, or <see langword="null"/> when it names none.</summary>
    public static string? DataDirectory(string unit)
    {
        foreach (var line in unit.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(DataLine, StringComparison.Ordinal) && trimmed.Length > DataLine.Length)
            {
                return trimmed[DataLine.Length..];
            }
        }

        return null;
    }

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex NamePattern();
}
