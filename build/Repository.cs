namespace Build;

/// <summary>A failure the build explains in its message, printed without a stack trace.</summary>
internal sealed class BuildException(string message) : Exception(message);

internal static class Repository
{
    /// <summary>The repository's root: the nearest folder above this program that holds <c>Supervisors.slnx</c>.</summary>
    public static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Join(folder.FullName, "Supervisors.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new BuildException("Supervisors.slnx is in no folder above the build program: run it from the repository.");
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or under it.</summary>
    public static bool IsUnder(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.GetFullPath(path);
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return full.Equals(parent, comparison) || full.StartsWith(parent + Path.DirectorySeparatorChar, comparison);
    }
}
