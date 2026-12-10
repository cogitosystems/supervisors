using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>What <c>install</c> was asked for.</summary>
/// <param name="DataDirectory">The supervisor's data folder, <c>--data</c>.</param>
/// <param name="ConnectionKey">The connection key, <c>--key</c>, or <see langword="null"/> to be asked for it.</param>
/// <param name="Unit">The installation's name, <c>--unit</c>: its service, user and credentials.</param>
/// <param name="StoreKeyFromStandardInput">Whether the person supplies the store key on standard input, <c>--store-key -</c>.</param>
/// <param name="KeySource">
/// The store key's source, <c>--key-source</c>: <see cref="StoreKeySource.Systemd"/> or <see cref="StoreKeySource.Cogito2"/>,
/// or <see langword="null"/> when none is named, which is <see cref="StoreKeySource.Cogito2"/> on every machine (Feature
/// 0030, ADR-0045).
/// </param>
/// <param name="SupervisorName">What the supervisor is called at enrolment, <c>--name</c>, or <see langword="null"/> for the host name (ADR-0067).</param>
internal sealed record InstallOptions(
    string? DataDirectory,
    string? ConnectionKey,
    string Unit,
    bool StoreKeyFromStandardInput,
    StoreKeySource? KeySource = null,
    string? SupervisorName = null);

/// <summary>What <c>uninstall</c> was asked for.</summary>
internal sealed record UninstallOptions(string Unit, bool DeleteData);

/// <summary>
/// The verbs <c>install</c> and <c>uninstall</c>, which <c>supervisor.sh</c> fronts (ADR-0264): they are read off the
/// command line here, before any host is built, and carried out by <see cref="Installer"/>. Only <c>local</c>'s variant
/// dispatches them (#3, D5).
/// </summary>
public static class InstallCommand
{
    private const string Install = "install";
    private const string Uninstall = "uninstall";

    private const string Usage =
        """
        Usage:
          sudo ./supervisor.sh install --data <folder> --key <connection key> [--name <name>] [--unit <unit>] [--key-source systemd|cogito2] [--store-key -]
          sudo ./supervisor.sh uninstall [--unit <unit>] [--delete-data]
        """;

    public static bool Handles(string[] args) => args.Length > 0 && args[0] is Install or Uninstall;

    /// <summary>
    /// Installs or uninstalls on this machine, answering the exit code; <paramref name="platform"/> is the address a bare
    /// token connects to (ADR-0074), or none.
    /// </summary>
    public static Task<int> RunAsync(string[] args, TextWriter output, Uri? platform) => RunAsync(args, new HostCommands(), output, platform);

    internal static async Task<int> RunAsync(string[] args, IHostCommands host, TextWriter output, Uri? platform = null)
    {
        var installer = new Installer(host, output, platformAddress: platform);
        try
        {
            return args[0] == Install
                ? await installer.InstallAsync(ParseInstall(args.AsSpan(1)))
                : await installer.UninstallAsync(ParseUninstall(args.AsSpan(1)));
        }
        catch (FormatException ex)
        {
            output.WriteLine(ex.Message);
            output.WriteLine(Usage);
            return Installer.Refused;
        }
    }

    internal static InstallOptions ParseInstall(ReadOnlySpan<string> args)
    {
        string? data = null, key = null, supervisorName = null;
        var unit = SystemdUnit.DefaultName;
        var storeKey = false;
        StoreKeySource? keySource = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data":
                    data = Value(args, ref i);
                    break;
                case "--key":
                    key = Value(args, ref i);
                    break;
                case "--name":
                    // What the supervisor is called at enrolment (ADR-0067), carried into the unit's command line.
                    supervisorName = Value(args, ref i);
                    if (!IsSupervisorName(supervisorName))
                    {
                        throw new FormatException($"--name is 1 to {Connection.Connector.MaxNameLength} characters, none of them a control character.");
                    }

                    break;
                case "--unit":
                    unit = Value(args, ref i);
                    break;
                case "--store-key":
                    // Only ever read from standard input: a key given here would sit in the shell's history and the process list.
                    if (Value(args, ref i) != "-")
                    {
                        throw new FormatException("--store-key takes only '-': pipe the key to standard input, so that it is in no argument.");
                    }

                    storeKey = true;
                    break;
                case "--key-source":
                    // Only the two a Linux service can be installed with (ADR-0040): sealed to this machine, or released by Cogito².
                    keySource = Value(args, ref i) switch
                    {
                        "systemd" => StoreKeySource.Systemd,
                        "cogito2" => StoreKeySource.Cogito2,
                        var other => throw new FormatException($"--key-source is systemd or cogito2, not '{other}'."),
                    };
                    break;
                default:
                    throw new FormatException($"install does not take '{args[i]}'.");
            }
        }

        return new InstallOptions(data, key, unit, storeKey, keySource, supervisorName);
    }

    internal static UninstallOptions ParseUninstall(ReadOnlySpan<string> args)
    {
        var unit = SystemdUnit.DefaultName;
        var deleteData = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--unit":
                    unit = Value(args, ref i);
                    break;
                case "--name":
                    // --name named the unit until ADR-0067: say what does now, rather than uninstall another one
                    throw new FormatException("uninstall names the installation with --unit, not --name.");
                case "--delete-data":
                    deleteData = true;
                    break;
                default:
                    throw new FormatException($"uninstall does not take '{args[i]}'.");
            }
        }

        return new UninstallOptions(unit, deleteData);
    }

    // A supervisor's name (ADR-0067): 1 to 64 characters, none a control character, so that it fits one line of a unit.
    private static bool IsSupervisorName(string name) =>
        name.Trim().Length is > 0 and <= Connection.Connector.MaxNameLength && !name.Any(char.IsControl);

    private static string Value(ReadOnlySpan<string> args, ref int index)
    {
        if (index + 1 >= args.Length)
        {
            throw new FormatException($"{args[index]} needs a value.");
        }

        return args[++index];
    }
}
