namespace Cogito.Supervisor.Host.Preflight;

/// <summary>The machine as the preflight reads it, behind an interface so that its tests fake one: disk, folders and files.</summary>
public interface IPreflightMachine
{
    /// <summary>The bytes free to this process on the volume that holds <paramref name="path"/>.</summary>
    long FreeBytes(string path);

    /// <summary>Makes the folder if it is not there.</summary>
    void CreateDirectory(string path);

    /// <summary>Writes an empty file, which must not be there yet.</summary>
    void CreateFile(string path);

    void DeleteFile(string path);

    bool FileExists(string path);
}

/// <summary>The machine the supervisor runs on.</summary>
public sealed class PreflightMachine : IPreflightMachine
{
    public long FreeBytes(string path) => new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void CreateFile(string path)
    {
        using var _ = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void DeleteFile(string path) => File.Delete(path);

    public bool FileExists(string path) => File.Exists(path);
}
