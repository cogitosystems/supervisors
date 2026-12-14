namespace Cogito.Supervisor.Providers.Setup;

/// <summary>
/// What a machine wrote, read when it failed to become ready (#44): the end of cloud-init's log, or its console's output
/// when nothing can be run on it. A provider logs it whole, and ends the failure with its last lines.
/// </summary>
public static class MachineOutput
{
    /// <summary>Run when a bootstrap failed or ran out of time: the end of cloud-init's log, where the step that failed wrote.</summary>
    public const string BootstrapLogScript = "tail -n 200 /var/log/cloud-init-output.log";

    /// <summary>The longest failure that ends with what the machine wrote; the log keeps all of it.</summary>
    public const int MaxFailureMessage = 500;

    private const string Ended = " It ended: ";

    private const string Between = " | ";

    /// <summary>
    /// The failure ended by as many of the last lines of what the machine wrote as fit within
    /// <see cref="MaxFailureMessage"/>, the last of them cut from its start when it alone does not fit; the failure as it
    /// is when nothing was written.
    /// </summary>
    public static string EndingWith(string failure, string written)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(written);
        var lines = written.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var room = MaxFailureMessage - failure.Length - Ended.Length;
        if (lines.Length == 0 || room <= 0)
        {
            return failure;
        }

        var kept = new List<string>();
        var used = 0;
        for (var at = lines.Length - 1; at >= 0; at--)
        {
            var needs = lines[at].Length + (kept.Count == 0 ? 0 : Between.Length);
            if (used + needs > room)
            {
                break;
            }

            kept.Insert(0, lines[at]);
            used += needs;
        }

        if (kept.Count == 0)
        {
            kept.Add("…" + lines[^1][^(room - 1)..]);
        }

        return failure + Ended + string.Join(Between, kept);
    }

    /// <summary>What was written, trimmed, for the log: "(nothing)" when it is empty.</summary>
    public static string Written(string output) => output?.Trim() is { Length: > 0 } text ? text : "(nothing)";
}
