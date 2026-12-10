using System.Globalization;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// Whether a Setup speaks a launcher contract a supervisor drives (ADR-0062): the contracts its bundle's manifest states
/// (<c>launcher</c>, one per major), against the one the supervisor speaks. The supervisor and <c>local</c>'s launcher
/// both read this one rule, and refuse in the same words.
/// </summary>
public static partial class LauncherContracts
{
    /// <summary>
    /// The launcher contract this supervisor and its launcher speak: <c>protocol/versions.json</c>'s <c>launcher</c>
    /// (ADR-0042), which a test holds them to.
    /// </summary>
    public const string Current = "2.6";

    /// <summary>
    /// What <c>local</c>'s launcher says, refusing every target but <c>status</c>, on a machine where no bundle has been
    /// run through it, so that it holds no Setup to run (ADR-0061).
    /// </summary>
    public const string NothingRun = "no harness bundle has been run on this machine yet";

    /// <summary>Whether <paramref name="version"/> is a contract's version, <c>MAJOR.MINOR</c>.</summary>
    public static bool IsVersion(string version) => VersionPattern().IsMatch(version);

    /// <summary>
    /// Whether a Setup stating <paramref name="stated"/> speaks <paramref name="speaks"/>'s major: when it states none
    /// (<see langword="null"/>: a bundle before the field, driven as before), or states one of that major. A lower or
    /// higher minor of the same major is driven, as every target added in a minor fails by name on a Setup before it.
    /// </summary>
    public static bool Speaks(IReadOnlyList<string>? stated, string speaks) =>
        stated is null || stated.Any(contract => Major(contract) == Major(speaks));

    /// <summary>
    /// Why a release whose Setup states <paramref name="stated"/> is refused by one that speaks <paramref name="speaks"/>:
    /// <c>Harness release echo 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.5: a supervisor
    /// release that speaks 3 installs it.</c>
    /// </summary>
    /// <param name="release">The release, as <c>echo 1.4.0</c>, or its version alone where its name isn't known.</param>
    public static string Refusal(string release, IReadOnlyList<string> stated, string speaks)
    {
        ArgumentNullException.ThrowIfNull(stated);
        if (stated.Count == 0)
        {
            return $"Harness release {release}'s Setup speaks no launcher contract, and this supervisor speaks {speaks}: no supervisor release installs it.";
        }

        var majors = stated.Select(Major).Distinct().Select(major => major.ToString(CultureInfo.InvariantCulture)).ToList();
        return $"Harness release {release}'s Setup speaks launcher contract{(stated.Count > 1 ? "s" : string.Empty)} {Join(stated)}, and this supervisor speaks {speaks}: a supervisor release that speaks {Join(majors, "or")} installs it.";
    }

    private static int Major(string version) =>
        int.TryParse(version.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : -1;

    private static string Join(IReadOnlyList<string> items, string last = "and") =>
        items.Count == 1 ? items[0] : $"{string.Join(", ", items.Take(items.Count - 1))} {last} {items[^1]}";

    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex VersionPattern();
}
