using System.Reflection;
using System.Runtime.InteropServices;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// The machine a node runs on and the node's own version, which each heartbeat reports so that its owners can see
/// them (spike #138). The operating system is named as a person would: a Linux distribution by its
/// <c>PRETTY_NAME</c>, Windows and macOS by their version.
/// </summary>
public sealed record HostReport(string Os, string Architecture, string? Version)
{
    /// <summary>This process's machine, and the version of the program it runs.</summary>
    public static HostReport Current { get; } = new(OperatingSystemName(), RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), ProgramVersion());

    private static string OperatingSystemName()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"Windows {Environment.OSVersion.Version}";
        }

        if (OperatingSystem.IsMacOS())
        {
            return $"macOS {Environment.OSVersion.Version}";
        }

        if (OperatingSystem.IsLinux() && PrettyName("/etc/os-release") is { } name)
        {
            return name;
        }

        return RuntimeInformation.OSDescription;
    }

    private static string? PrettyName(string path)
    {
        try
        {
            var line = File.ReadLines(path).FirstOrDefault(line => line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal));
            var value = line?["PRETTY_NAME=".Length..].Trim().Trim('"');
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // MinVer's informational version, without the commit it appends after a '+'.
    private static string? ProgramVersion()
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version?.Split('+')[0];
    }
}
