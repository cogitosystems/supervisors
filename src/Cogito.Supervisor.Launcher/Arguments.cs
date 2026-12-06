namespace Cogito.Supervisor.Launcher;

/// <summary>
/// The launcher's command line, <c>cogito-launcher &lt;target&gt; [options]</c>: its target, the bundle
/// <c>--bundle &lt;path&gt;</c> names, taken out, and every other argument as given, passed through to Setup.
/// </summary>
internal sealed record Arguments(string? Target, string? Bundle, IReadOnlyList<string> Rest)
{
    public const string BundleOption = "--bundle";

    /// <exception cref="LauncherException"><c>--bundle</c> is given twice, without a path, or as <c>--bundle=</c>.</exception>
    public static Arguments Split(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var target = args.Count > 0 && !args[0].StartsWith('-') ? args[0] : null;
        string? bundle = null;
        var rest = new List<string>();
        for (var at = target is null ? 0 : 1; at < args.Count; at++)
        {
            var argument = args[at];
            if (argument == BundleOption)
            {
                if (bundle is not null)
                {
                    throw LauncherException.Refuse($"{BundleOption} is given twice: a run is given one bundle.");
                }

                bundle = at + 1 < args.Count && args[at + 1].Length > 0
                    ? args[++at]
                    : throw LauncherException.Refuse($"{BundleOption} needs the path of a bundle (.tar.gz).");
            }
            else if (argument.StartsWith(BundleOption + "=", StringComparison.Ordinal))
            {
                throw LauncherException.Refuse($"{BundleOption} takes its path as the next argument: {BundleOption} <path>.");
            }
            else
            {
                rest.Add(argument);
            }
        }

        return new Arguments(target, bundle, rest);
    }
}
