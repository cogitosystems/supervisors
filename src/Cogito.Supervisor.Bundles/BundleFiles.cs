namespace Cogito.Supervisor.Bundles;

/// <summary>
/// The files of an extracted bundle, read as Setup's host reads them (cogitosystems/cogito2@54d2323a,
/// <c>Cogito2.Gateway.Setup/Host</c>): a link is listed and never followed, so that a bundle holding one is refused.
/// </summary>
internal static class BundleFiles
{
    /// <summary>A path relative to a bundle (separated by <c>/</c>) under <paramref name="folder"/>.</summary>
    public static string Under(string folder, string relative) =>
        Path.Join(folder, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Whether <paramref name="path"/> is a link, to a file or a folder.</summary>
    public static bool IsLink(string path) =>
        (File.Exists(path) ? new FileInfo(path).LinkTarget : Directory.Exists(path) ? new DirectoryInfo(path).LinkTarget : null) is not null;

    /// <summary>Every file under <paramref name="folder"/>, relative to it and separated by <c>/</c>. A link is listed, never followed.</summary>
    public static IReadOnlyList<string> List(string folder)
    {
        var files = new List<string>();
        Walk(new DirectoryInfo(folder), string.Empty, files);
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static void Walk(DirectoryInfo directory, string prefix, List<string> files)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo child && entry.LinkTarget is null)
            {
                Walk(child, $"{prefix}{entry.Name}/", files);
            }
            else
            {
                // a file, or a link of either kind: listed, so that a bundle holding one it did not list is refused
                files.Add(prefix + entry.Name);
            }
        }
    }
}
