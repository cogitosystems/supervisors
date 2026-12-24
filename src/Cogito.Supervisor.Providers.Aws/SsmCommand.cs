using System.Globalization;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers.Aws;

// Every SSM command keeps the end of its output (feature 0087 R7, ADR-0094). SSM Run Command returns the first 24,000
// characters of standard output, so a long install's failure, at its end, would be lost. The command is wrapped: written
// to a temporary script and run under timeout, both streams into a temporary file (each made with mktemp and removed on
// exit), its own exit code kept; the file printed whole when it is at most 24,000 bytes, which leaves every status and
// install-key exactly as it was; past that, a first line [cut: <n> bytes left out] and then the file's last bytes, the
// two together under 24,000. The command's own timeout is enforced here, a minute within SSM's, so that one that runs out
// of time still answers what it wrote, with a first line [timed out]. Neither line holds anything of the command's.
internal static partial class SsmCommand
{
    // What SSM keeps of standard output, from its start.
    public const int Limit = 24000;

    // What is kept of a longer output, from its end, leaving room for the line before it.
    public const int Kept = 23950;

    // How much longer SSM is given than the command, for the wrapper to answer.
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    private const string Delimiter = "COGITO_SSM_COMMAND";

    // The command as it is sent: commands, wrapped, its time limited to timeout.
    public static string Wrap(string commands, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var seconds = ((int)Math.Ceiling(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return string.Join(
            '\n',
            "o=$(mktemp) || exit 125; s=$(mktemp) || exit 125; trap 'rm -f \"$o\" \"$s\"' EXIT",
            $"cat >\"$s\" <<'{Delimiter}'",
            commands.ReplaceLineEndings("\n").TrimEnd('\n'),
            Delimiter,
            $"timeout -k 10 {seconds} sh \"$s\" >\"$o\" 2>&1; c=$?",
            "if [ \"$c\" -eq 124 ] || [ \"$c\" -eq 137 ]; then echo '[timed out]'; fi",
            "n=$(wc -c <\"$o\" | tr -d ' ')",
            $"if [ \"$n\" -le {Limit} ]; then cat \"$o\"; else echo \"[cut: $((n-{Kept})) bytes left out]\"; tail -c {Kept} \"$o\"; fi",
            "exit $c");
    }

    // What SSM answered of a wrapped command: the command's output without the wrapper's lines, whether it was cut, and
    // whether it ran out of its time.
    public static (string Output, bool Cut, bool TimedOut) Unwrap(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var timedOut = false;
        var cut = false;
        while (Header().Match(output) is { Success: true } header)
        {
            timedOut |= header.Groups["timed"].Success;
            cut |= header.Groups["cut"].Success;
            output = output[header.Length..];
        }

        return (output, cut, timedOut);
    }

    [GeneratedRegex(@"\A(?:(?<timed>\[timed out\])|(?<cut>\[cut: [0-9]+ bytes left out\]))\r?\n")]
    private static partial Regex Header();
}
