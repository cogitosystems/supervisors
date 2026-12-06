using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Launcher;

/// <summary>
/// The order of versions by SemVer 2.0.0's precedence (§11): major, minor and patch by number; a pre-release below its
/// release; pre-release identifiers one by one, numbers by value and below any other, others in ASCII order, and more of
/// them above fewer; build metadata ignored.
/// </summary>
internal static partial class SemVer
{
    /// <summary>
    /// Below zero when <paramref name="left"/> precedes <paramref name="right"/>, zero when neither does, above zero when
    /// it follows; <see langword="null"/> when either isn't a version.
    /// </summary>
    public static int? Compare(string left, string right)
    {
        if (Parse(left) is not { } a || Parse(right) is not { } b)
        {
            return null;
        }

        for (var at = 0; at < 3; at++)
        {
            if (CompareNumbers(a.Numbers[at], b.Numbers[at]) is var order and not 0)
            {
                return order;
            }
        }

        return (a.Prerelease, b.Prerelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => ComparePrerelease(a.Prerelease, b.Prerelease),
        };
    }

    private static int ComparePrerelease(string[] a, string[] b)
    {
        for (var at = 0; at < Math.Min(a.Length, b.Length); at++)
        {
            var aNumber = IsNumber(a[at]);
            var bNumber = IsNumber(b[at]);
            var order = (aNumber, bNumber) switch
            {
                (true, true) => CompareNumbers(a[at], b[at]),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[at], b[at]),
            };

            if (order != 0)
            {
                return Math.Sign(order);
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private static bool IsNumber(string identifier) => identifier.All(char.IsAsciiDigit);

    // two strings of digits by their value, however long: the longer without leading zeros is the larger
    private static int CompareNumbers(string a, string b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : Math.Sign(string.CompareOrdinal(a, b));
    }

    private static (string[] Numbers, string[]? Prerelease)? Parse(string version)
    {
        var match = VersionPattern().Match(version);
        if (!match.Success)
        {
            return null;
        }

        string[] numbers = [match.Groups["major"].Value, match.Groups["minor"].Value, match.Groups["patch"].Value];
        return (numbers, match.Groups["pre"].Success ? match.Groups["pre"].Value.Split('.') : null);
    }

    // SemVer 2.0.0's grammar, less its limits on leading zeros, which a version that has one is ordered by its value despite
    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
    private static partial Regex VersionPattern();
}
