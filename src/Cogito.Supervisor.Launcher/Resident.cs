using System.Text.Json;

namespace Cogito.Supervisor.Launcher;

/// <summary>
/// The resident Setup (ADR-0061): the newest Setup the launcher has verified in a bundle and run, kept to run targets
/// given no bundle, and its version. It only moves forward, as cogito2 ADR-0521 had the launcher: an older Setup may not
/// know a newer bundle's signer or targets.
/// </summary>
internal sealed class Resident(LauncherPaths paths, ILauncherHost host)
{
    /// <summary><c>0755</c>: the resident, which only root may change.</summary>
    public const UnixFileMode Program =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary><c>0700</c>: the launcher's folders, root's alone.</summary>
    public const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode RecordMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Whether there is a resident Setup.</summary>
    public bool Exists => File.Exists(paths.ResidentSetup);

    /// <summary>The resident's version, or <see langword="null"/> when no record says one.</summary>
    public string? Read()
    {
        if (!File.Exists(paths.Record))
        {
            return null;
        }

        try
        {
            using var record = JsonDocument.Parse(File.ReadAllText(paths.Record));
            return record.RootElement.ValueKind == JsonValueKind.Object
                && record.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                    ? version.GetString()
                    : null;
        }
        catch (JsonException)
        {
            // a record that isn't one is none: the next bundle run is kept
            return null;
        }
    }

    /// <summary>
    /// Keeps <paramref name="setup"/>, a verified bundle's Setup of <paramref name="version"/>, as the resident when there is
    /// none, or its version is higher in SemVer order than the resident's; each file written to a temporary name and
    /// renamed, the program first. Answers whether it was kept.
    /// </summary>
    public bool Keep(string setup, string version)
    {
        var current = this.Exists ? this.Read() : null;
        if (current is not null && SemVer.Compare(version, current) is not > 0)
        {
            return false;
        }

        host.CreateDirectory(paths.ResidentFolder, Private);

        var program = paths.ResidentSetup + ".new";
        File.Copy(setup, program, overwrite: true);
        host.SetMode(program, Program);
        File.Move(program, paths.ResidentSetup, overwrite: true);

        var record = paths.Record + ".new";
        File.WriteAllText(record, JsonSerializer.Serialize(new Dictionary<string, string> { ["version"] = version }) + "\n");
        host.SetMode(record, RecordMode);
        File.Move(record, paths.Record, overwrite: true);
        return true;
    }
}
