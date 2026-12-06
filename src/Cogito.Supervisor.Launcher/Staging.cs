using System.Formats.Tar;
using System.IO.Compression;
using Cogito.Supervisor.Bundles;

namespace Cogito.Supervisor.Launcher;

/// <summary>
/// A bundle extracted for one run (ADR-0061), into <c>staging/&lt;guid&gt;/</c>, root's and <c>0700</c>, before anything
/// in it is verified: so it takes files and folders alone, inside the folder, and nothing it holds is made setuid or
/// writable by another. What is left of a run cut short is deleted by the next.
/// </summary>
internal sealed class Staging(LauncherPaths paths, ILauncherHost host)
{
    private const UnixFileMode Permissions =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode Folder = Permissions;

    /// <summary>A new folder for this run's bundle, once every folder an earlier run left is deleted.</summary>
    public string Create()
    {
        host.CreateDirectory(paths.Staging, Resident.Private);
        foreach (var left in Directory.EnumerateFileSystemEntries(paths.Staging))
        {
            Delete(left);
        }

        var folder = Path.Join(paths.Staging, Guid.NewGuid().ToString("N"));
        host.CreateDirectory(folder, Resident.Private);
        return folder;
    }

    /// <summary>Extracts the bundle at <paramref name="tarGz"/> into <paramref name="folder"/>.</summary>
    /// <exception cref="BundleException">It isn't a <c>.tar.gz</c>, or holds an entry that isn't a file or folder inside it.</exception>
    public void Extract(string tarGz, string folder)
    {
        try
        {
            using var file = File.OpenRead(tarGz);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                this.Extract(tarGz, entry, folder);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException)
        {
            throw new BundleException($"{tarGz} is not a bundle: it is not a .tar.gz ({ex.Message}).", ex);
        }
    }

    /// <summary>Deletes a path under the staging folder, a folder with all it holds; what can't be deleted is left for the next run.</summary>
    public static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
            {
                Directory.Delete(path, recursive: true);
            }
            else
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the next bundled run deletes it
        }
    }

    private void Extract(string tarGz, TarEntry entry, string folder)
    {
        if (entry.EntryType is TarEntryType.GlobalExtendedAttributes)
        {
            return;
        }

        var name = BundleArchive.Relative(entry.Name);
        if (name.Length == 0 || name == ".")
        {
            return;
        }

        if (name.StartsWith('/') || name.Contains('\\') || name.Contains(':') || name.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new BundleException($"{tarGz} holds {entry.Name}, which is not a path inside a bundle.");
        }

        var path = Path.Join(folder, name.Replace('/', Path.DirectorySeparatorChar));
        switch (entry.EntryType)
        {
            case TarEntryType.Directory:
                host.CreateDirectory(path, Folder);
                break;
            case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                if (File.Exists(path) || Directory.Exists(path))
                {
                    throw new BundleException($"{tarGz} holds {name} twice.");
                }

                host.CreateDirectory(Path.GetDirectoryName(path)!, Folder);
                using (var written = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    entry.DataStream?.CopyTo(written);
                }

                // its permissions, less setuid, setgid and sticky, and less writing by another
                host.SetMode(path, entry.Mode & Permissions & ~(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
                break;
            default:
                throw new BundleException($"{tarGz} holds {name}, a {entry.EntryType} entry: a bundle holds files and folders alone.");
        }
    }
}
