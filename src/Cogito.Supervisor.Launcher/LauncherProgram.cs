using Cogito.Supervisor.Bundles;

namespace Cogito.Supervisor.Launcher;

/// <summary>
/// <c>cogito-launcher &lt;target&gt; [options]</c> (feature 0040, ADR-0061), run as root by the supervisor through its
/// one sudoers rule. With <c>--bundle &lt;path&gt;</c> it extracts the bundle, verifies it against the supervisor's
/// bundle keys, refuses one built for another machine or whose Setup speaks no launcher contract it speaks (ADR-0062),
/// runs that bundle's Setup with every other argument, keeps it as the resident when it is newer, and deletes what it
/// extracted. Without, it runs the resident Setup, or, where no bundle has been run, answers <c>status</c> itself and
/// refuses the rest. Setup's output and exit code are its own, standard input goes to Setup unread, and its own lines
/// start <c>cogito-launcher:</c>; a refusal of its own is exit <c>2</c>, its last line saying why.
/// </summary>
internal sealed class LauncherProgram(ILauncherHost host, TextWriter output, IBundleVerifier verifier, LauncherPaths paths)
{
    public const string Prefix = "cogito-launcher: ";

    /// <summary>What <c>status</c> answers for a harness on a machine where no bundle has been run: nothing installed.</summary>
    public const string NothingInstalled =
        """{"installed":null,"key_source":null,"connected":false,"active":false,"runtime":null,"sandbox":null}""";

    private const string Usage = "cogito-launcher <target> [--bundle <path>] [options]";

    private const UnixFileMode WritableByAnother = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    private readonly Resident resident = new(paths, host);

    private readonly Staging staging = new(paths, host);

    /// <summary>The launcher's run, answering its exit code: the tests' entry.</summary>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args, ILauncherHost host, TextWriter output, IBundleVerifier verifier, LauncherPaths? paths = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            return await new LauncherProgram(host, output, verifier, paths ?? new LauncherPaths()).RunAsync(Arguments.Split(args));
        }
        catch (LauncherException ex)
        {
            output.WriteLine(Prefix + ex.Message);
            return ex.Code;
        }
        catch (Exception ex)
        {
            // anything else ends the run with one line, never a trace, as its contract's exit 1
            output.WriteLine($"{Prefix}it failed unexpectedly: {ex.Message}");
            return LauncherException.Failed;
        }
    }

    private async Task<int> RunAsync(Arguments arguments)
    {
        // the usage first, which needs no root, so that anyone may see what it is
        var target = arguments.Target ?? throw LauncherException.Refuse($"no target was given. Usage: {Usage}");

        if (!host.IsRoot)
        {
            throw LauncherException.Refuse("it runs Setup, which changes the machine, and must be run as root: sudo -n cogito-launcher <target> …");
        }

        this.RequireRootsAlone(host.ProcessPath ?? throw new InvalidOperationException("its own file isn't known."), FileKind.File);

        return arguments.Bundle is { } bundle
            ? await this.RunBundleAsync(target, bundle, arguments.Rest)
            : await this.RunResidentAsync(target, arguments.Rest);
    }

    private async Task<int> RunBundleAsync(string target, string bundle, IReadOnlyList<string> rest)
    {
        if (!File.Exists(bundle))
        {
            throw LauncherException.Refuse($"there is no bundle at {bundle}.");
        }

        if (!Directory.Exists(paths.Root))
        {
            host.CreateDirectory(paths.Root, Resident.Private);
        }

        this.RequireRootsAlone(paths.Root, FileKind.Directory);

        var folder = this.staging.Create();
        try
        {
            BundleLayout layout;
            try
            {
                this.staging.Extract(bundle, folder);
                var key = verifier.Verify(folder);
                layout = BundleLayout.Read(folder);
                output.WriteLine($"{Prefix}verified {layout.Version} for {layout.Rid} with {key}");
            }
            catch (BundleException ex)
            {
                throw LauncherException.Refuse(ex.Message);
            }

            var machine = host.RuntimeIdentifier;
            if (layout.Rid != machine)
            {
                throw LauncherException.Refuse($"the bundle of {layout.Version} is for {layout.Rid}, and this machine is {machine ?? "none a bundle is built for"}.");
            }

            if (!LauncherContracts.Speaks(layout.LauncherContracts, LauncherContracts.Current))
            {
                throw LauncherException.Refuse(LauncherContracts.Refusal(layout.Version, layout.LauncherContracts!, LauncherContracts.Current));
            }

            if (!File.Exists(layout.SetupExecutable))
            {
                throw LauncherException.Refuse($"the bundle of {layout.Version} holds no Setup ({BundleLayout.SetupFolder}/{LauncherPaths.SetupProgram}).");
            }

            output.WriteLine($"{Prefix}running Setup {layout.Version}");
            var code = await host.RunAsync(layout.SetupExecutable, [target, .. rest]);

            // whatever Setup answered: it was verified, and ran
            if (this.resident.Keep(layout.SetupExecutable, layout.Version))
            {
                output.WriteLine($"{Prefix}kept Setup {layout.Version} as resident");
            }

            return code;
        }
        finally
        {
            Staging.Delete(folder);
        }
    }

    private async Task<int> RunResidentAsync(string target, IReadOnlyList<string> rest)
    {
        if (!this.resident.Exists)
        {
            if (target == "status")
            {
                output.WriteLine($"{Prefix}{LauncherContracts.NothingRun}: nothing is installed");
                output.WriteLine(NothingInstalled);
                return 0;
            }

            throw LauncherException.Refuse($"{LauncherContracts.NothingRun}, so there is no Setup to run {target} with: deploying a harness brings one.");
        }

        this.RequireRootsAlone(paths.ResidentSetup, FileKind.File);
        output.WriteLine($"{Prefix}running Setup {this.resident.Read() ?? "of no recorded version"}");
        return await host.RunAsync(paths.ResidentSetup, [target, .. rest]);
    }

    /// <summary>
    /// Refuses unless <paramref name="path"/> is a <paramref name="kind"/> (never a link), and it and every folder above it
    /// are root's and writable by no one else (as Setup refuses, cogito2 ADR-0278): whoever could change one could change
    /// what root runs.
    /// </summary>
    private void RequireRootsAlone(string path, FileKind kind)
    {
        var status = host.Status(path, followLinks: false) ?? throw LauncherException.Refuse($"{path} is not there.");
        if (status.Kind != kind)
        {
            throw LauncherException.Refuse($"{path} is {Describe(status.Kind)}, not {Describe(kind)}: it runs only what is root's alone.");
        }

        RequireRootsAlone(path, status);
        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            RequireRootsAlone(folder, host.Status(folder, followLinks: true) ?? throw LauncherException.Refuse($"{folder} is not there."));
        }
    }

    private static void RequireRootsAlone(string path, FileStatus status)
    {
        if (status.Owner != 0)
        {
            throw LauncherException.Refuse($"{path} is not root's (its owner is user {status.Owner}): it runs only what is root's alone.");
        }

        if ((status.Mode & WritableByAnother) != 0)
        {
            throw LauncherException.Refuse($"{path} is writable by {((status.Mode & UnixFileMode.OtherWrite) != 0 ? "anyone" : "its group")}: it runs only what is root's alone.");
        }
    }

    private static string Describe(FileKind kind) => kind switch
    {
        FileKind.File => "a file",
        FileKind.Directory => "a folder",
        FileKind.Link => "a link",
        _ => "neither a file nor a folder",
    };
}
