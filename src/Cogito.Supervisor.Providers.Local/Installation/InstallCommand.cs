using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Providers.Local.Installation;

/// <summary>What <c>install</c> was asked for.</summary>
/// <param name="DataDirectory">The supervisor's data folder, <c>--data</c>.</param>
/// <param name="ConnectionKey">The connection key, <c>--key</c>, or <see langword="null"/> to be asked for it.</param>
/// <param name="Name">The installation's name, <c>--name</c>.</param>
/// <param name="StoreKeyFromStandardInput">Whether the person supplies the store key on standard input, <c>--store-key -</c>.</param>
/// <param name="KeySource">
/// The store key's source, <c>--key-source</c>: <see cref="StoreKeySource.Systemd"/> or <see cref="StoreKeySource.Cogito2"/>,
/// or <see langword="null"/> when none is named, which is <see cref="StoreKeySource.Cogito2"/> on every machine (Feature
/// 0030, ADR-0045).
/// </param>
internal sealed record InstallOptions(
    string? DataDirectory,
    string? ConnectionKey,
    string Name,
    bool StoreKeyFromStandardInput,
    StoreKeySource? KeySource = null);

/// <summary>What <c>uninstall</c> was asked for.</summary>
internal sealed record UninstallOptions(string Name, bool DeleteData);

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
          sudo ./supervisor.sh install --data <folder> --key <connection key> [--name <name>] [--key-source systemd|cogito2] [--store-key -]
          sudo ./supervisor.sh uninstall [--name <name>] [--delete-data]
        """;

    public static bool Handles(string[] args) => args.Length > 0 && args[0] is Install or Uninstall;

    /// <summary>Installs or uninstalls on this machine, answering the exit code.</summary>
    public static Task<int> RunAsync(string[] args, TextWriter output) => RunAsync(args, new HostCommands(), output);

    internal static async Task<int> RunAsync(string[] args, IHostCommands host, TextWriter output)
    {
        var installer = new Installer(host, output);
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
        string? data = null, key = null;
        var name = SystemdUnit.DefaultName;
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
                    name = Value(args, ref i);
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

        return new InstallOptions(data, key, name, storeKey, keySource);
    }

    internal static UninstallOptions ParseUninstall(ReadOnlySpan<string> args)
    {
        var name = SystemdUnit.DefaultName;
        var deleteData = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--name":
                    name = Value(args, ref i);
                    break;
                case "--delete-data":
                    deleteData = true;
                    break;
                default:
                    throw new FormatException($"uninstall does not take '{args[i]}'.");
            }
        }

        return new UninstallOptions(name, deleteData);
    }

    private static string Value(ReadOnlySpan<string> args, ref int index)
    {
        if (index + 1 >= args.Length)
        {
            throw new FormatException($"{args[index]} needs a value.");
        }

        return args[++index];
    }
}
