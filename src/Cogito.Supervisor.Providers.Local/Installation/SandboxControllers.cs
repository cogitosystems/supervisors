namespace Cogito.Supervisor.Providers.Local.Installation;

// The installer's copy of the rule that a machine running a harness with a sandbox has the cpu, memory and pids cgroup
// controllers (cogito2 ADR-0695), and of the diagnosis Setup gives when it hasn't, in cogito2 feature 0343 R5's words
// (ADR-0101). Setup's refusal stays the rule; a test pins each sentence, and a change to cogito2's words is followed here.
// It is pure, and never names a path it hasn't recognised.
internal static class SandboxControllers
{
    public const string ControllersPath = "/sys/fs/cgroup/cgroup.controllers";

    public const string CommandLinePath = "/proc/cmdline";

    public const string ModelPath = "/proc/device-tree/model";

    public const string PiCommandLinePath = "/boot/firmware/cmdline.txt";

    public const string NoCgroupsV2 = "This machine has no cgroups v2 (/sys/fs/cgroup/cgroup.controllers), which the sandbox needs to limit each agent.";

    private static readonly char[] Separators = [' ', '\n', '\r', '\t', '\0'];

    public static IReadOnlyList<string> Required { get; } = ["cpu", "memory", "pids"];

    // the required controllers the list in cgroup.controllers doesn't hold, in Required's order
    public static IReadOnlyList<string> Missing(string controllers)
    {
        var held = controllers.Split(Separators, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return [.. Required.Where(controller => !held.Contains(controller))];
    }

    public static string Diagnose(IReadOnlyList<string> missing, string cmdline, string model)
    {
        var disabledByCommandLine = DisabledBy(cmdline);
        var disabled = missing.Where(disabledByCommandLine.Contains).ToList();
        var absent = missing.Where(controller => !disabledByCommandLine.Contains(controller)).ToList();
        var sentences = new List<string>();

        if (disabled.Count > 0)
        {
            var parameter = $"cgroup_disable={string.Join(',', disabled)}";
            var enable = Enables(disabled);
            sentences.Add(IsPi(model)
                ? $"This machine's {List(disabled)} {Controllers(disabled)} {(disabled.Count == 1 ? "is" : "are")} disabled by its kernel command line ({parameter}). Add {enable} to the end of the one line in {PiCommandLinePath}, then reboot."
                : $"This machine's kernel command line disables the {List(disabled)} {Controllers(disabled)} ({parameter}). Remove it, or add {enable}, where this machine's boot loader keeps its command line, then reboot.");
        }

        if (absent.Count > 0)
        {
            sentences.Add($"This machine's kernel does not offer the {List(absent)} {Controllers(absent)}, which the sandbox needs to limit each agent.");
        }

        return string.Join(' ', sentences);
    }

    // ADR-0102: every missing controller disabled by the command line, on a Raspberry Pi; whether its cmdline.txt is one
    // line is the file's to say (ReadPiLine)
    public static bool IsPiFixable(IReadOnlyList<string> missing, string cmdline, string model)
    {
        var disabled = DisabledBy(cmdline);
        return missing.Count > 0 && missing.All(disabled.Contains) && IsPi(model);
    }

    // cmdline.txt's one line, without its ending, and the ending; null when it holds no line, or more than one
    public static PiCommandLine? ReadPiLine(string contents)
    {
        var ending = contents.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : contents.EndsWith('\n') ? "\n" : string.Empty;
        var line = contents[..^ending.Length];
        return line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal) || string.IsNullOrWhiteSpace(line)
            ? null
            : new PiCommandLine(line, ending);
    }

    // cgroup_enable=memory cgroup_enable=pids
    public static string Enables(IEnumerable<string> controllers) => string.Join(' ', controllers.Select(controller => $"cgroup_enable={controller}"));

    public static string Controllers(IReadOnlyList<string> controllers) => controllers.Count == 1 ? "controller" : "controllers";

    public static string List(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}",
    };

    // every controller a parameter on the command line names: it takes a comma-separated list
    internal static HashSet<string> Named(string cmdline, string parameter)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in cmdline.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.StartsWith(parameter, StringComparison.Ordinal))
            {
                named.UnionWith(word[parameter.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return named;
    }

    private static HashSet<string> DisabledBy(string cmdline) => Named(cmdline, "cgroup_disable=");

    private static bool IsPi(string model) => model.Trim(Separators).StartsWith("Raspberry Pi", StringComparison.Ordinal);
}

// the one line of a Raspberry Pi's /boot/firmware/cmdline.txt, and the line ending it had
internal sealed record PiCommandLine(string Line, string Ending)
{
    public bool Enables(string controller) => SandboxControllers.Named(this.Line, "cgroup_enable=").Contains(controller);

    // ADR-0102: " cgroup_enable=<c>" appended for each controller it doesn't already enable, its other words and its line
    // ending kept
    public string WithEnabled(IReadOnlyList<string> controllers)
    {
        var adding = controllers.Where(controller => !this.Enables(controller)).ToList();
        return adding.Count == 0
            ? this.Line + this.Ending
            : $"{this.Line.TrimEnd(' ', '\t')} {SandboxControllers.Enables(adding)}{this.Ending}";
    }
}
