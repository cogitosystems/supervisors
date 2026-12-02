namespace Cogito.Supervisor.Host.Installation;

/// <summary>What <c>install</c> was asked for.</summary>
/// <param name="DataDirectory">The supervisor's data folder, <c>--data</c>.</param>
/// <param name="ConnectionKey">The connection key, <c>--key</c>, or <see langword="null"/> to be asked for it.</param>
/// <param name="Name">The installation's name, <c>--name</c>.</param>
/// <param name="StoreKeyFromStandardInput">Whether the person supplies the store key on standard input, <c>--store-key -</c>.</param>
/// <param name="Provider">Where it makes its harnesses' machines, <c>--provider local</c>, the default (feature 0171).</param>
/// <param name="Releases">Where the <c>local</c> provider fetches bundles, <c>--releases</c>, passed into the unit when given (ADR-0342).</param>
internal sealed record InstallOptions(
    string? DataDirectory,
    string? ConnectionKey,
    string Name,
    bool StoreKeyFromStandardInput,
    string Provider = "local",
    string? Releases = null);

/// <summary>What <c>uninstall</c> was asked for.</summary>
internal sealed record UninstallOptions(string Name, bool DeleteData);

/// <summary>
/// The verbs <c>install</c> and <c>uninstall</c>, which <c>supervisor.sh</c> fronts (ADR-0264): they are read off the
/// command line here, before any host is built, and carried out by <see cref="Installer"/>.
/// </summary>
internal static class InstallCommand
{
    private const string Install = "install";
    private const string Uninstall = "uninstall";

    private const string Usage =
        """
        Usage:
          sudo ./supervisor.sh install --data <folder> --key <connection key> [--name <name>] [--store-key -]
                                       [--provider local] [--releases <address|folder>]
          sudo ./supervisor.sh uninstall [--name <name>] [--delete-data]
        """;

    public static bool Handles(string[] args) => args.Length > 0 && args[0] is Install or Uninstall;

    public static async Task<int> RunAsync(string[] args, IHostCommands host, TextWriter output)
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
        string provider = "local";
        string? releases = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data":
                    data = Value(args, ref i);
                    break;
                case "--provider":
                    provider = Value(args, ref i);
                    break;
                case "--releases":
                    releases = Value(args, ref i);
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
                default:
                    throw new FormatException($"install does not take '{args[i]}'.");
            }
        }

        return new InstallOptions(data, key, name, storeKey, provider, releases);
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
