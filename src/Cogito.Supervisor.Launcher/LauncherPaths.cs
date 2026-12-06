namespace Cogito.Supervisor.Launcher;

/// <summary>
/// Where the launcher is and keeps what it keeps (ADR-0061): itself at <see cref="Self"/>, and under <see cref="Root"/>
/// (root's, <c>0700</c>) the bundles it is running, extracted under <see cref="Staging"/>, and its resident Setup with its
/// version. The tests give another root.
/// </summary>
internal sealed class LauncherPaths(string root = LauncherPaths.DefaultRoot)
{
    /// <summary>Where <c>install</c> places the launcher, which the sudoers rule names.</summary>
    public const string Self = "/usr/local/sbin/cogito-launcher";

    public const string DefaultRoot = "/var/lib/cogito/launcher";

    /// <summary>The program a bundle's Setup is, in its <c>setup/</c> and as the resident.</summary>
    public const string SetupProgram = "Cogito2.Gateway.Setup";

    public string Root => root;

    /// <summary>Each bundled run's extracted bundle, in a folder of its own named by a GUID.</summary>
    public string Staging => Path.Join(root, "staging");

    /// <summary>The resident's folder, which holds no <c>manifest.json</c>, so that Setup run from it is a launcher.</summary>
    public string ResidentFolder => Path.Join(root, "setup");

    /// <summary>The newest Setup the launcher has verified and run.</summary>
    public string ResidentSetup => Path.Join(this.ResidentFolder, SetupProgram);

    /// <summary>The resident's version: <c>{ "version": "…" }</c>.</summary>
    public string Record => Path.Join(root, "launcher.json");
}
