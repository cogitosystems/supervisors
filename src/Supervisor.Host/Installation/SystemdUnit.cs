using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Host.Installation;

/// <summary>
/// The names and the unit of an installed supervisor (ADR-0264): the service <c>cogito-&lt;name&gt;</c>, its user of the
/// same name, and its store key sealed as a systemd credential. The key is in none of them.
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

    /// <summary>Where a <c>local</c> supervisor's one sudoers rule is written (ADR-0340).</summary>
    public static string SudoersDirectory => "/etc/sudoers.d";

    /// <summary>The sudoers rule's file: named without a dot, which sudo would skip.</summary>
    public static string SudoersPath(string name) => $"{SudoersDirectory}/{ServiceName(name)}";

    /// <summary>The one rule (ADR-0278, ADR-0340): the supervisor's user may run the launcher as root, and nothing else.</summary>
    public static string SudoersRule(string name, string launcher) => $"{ServiceName(name)} ALL=(root) NOPASSWD: {launcher}\n";

    /// <summary>
    /// The unit: the supervisor as its own user, its store key loaded from the sealed credential, with its provider and
    /// that provider's options (<c>--releases</c>), never restarted on the exit codes that say a person
    /// must act (2 no store key, 3 refused until allowed, 4 wrong kind, 5 refused for good), and confined to its data
    /// folder. A <c>local</c> supervisor reaches root through the launcher alone, so its unit leaves out
    /// <c>NoNewPrivileges</c>, which would stop <c>sudo</c>, and <c>ProtectSystem</c>, which would stop Setup writing the
    /// system under it (ADR-0341); every other kind keeps both.
    /// </summary>
    public static string Render(string name, string binaryPath, string dataDirectory, string user, string provider, IReadOnlyList<string>? arguments = null)
    {
        var options = string.Concat((arguments ?? []).Select(argument => " " + argument));
        var hardening = provider == "local" ? string.Empty : "NoNewPrivileges=yes\nProtectSystem=strict\n";

        return $"""
            [Unit]
            Description=Cogito² supervisor ({name})
            After=network-online.target
            Wants=network-online.target

            [Service]
            User={user}
            ExecStart={binaryPath} --data {dataDirectory} --key-source systemd --provider {provider}{options}
            LoadCredentialEncrypted=store-key:{CredentialPath(name)}
            Restart=on-failure
            RestartSec=10
            RestartPreventExitStatus=2 3 4 5
            {hardening}ProtectHome=yes
            PrivateTmp=yes
            {DataLine}{dataDirectory}

            [Install]
            WantedBy=multi-user.target

            """.ReplaceLineEndings("\n");
    }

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
