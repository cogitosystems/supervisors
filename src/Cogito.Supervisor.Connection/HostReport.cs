using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// The machine a node runs on and the node's own version, which each heartbeat reports so that its owners can see
/// them (spike #138). The operating system is named as a person would: a Linux distribution by its
/// <c>PRETTY_NAME</c>, Windows and macOS by their version. The build is the SHA-256 of the program's own executable,
/// lower-case hex, which the platform matches against the supervisor index to label a supervisor Official or Custom
/// (ADR-0018); none when the executable can't be read. The store key's source and what protects the store (ADR-0038)
/// are the host's to settle once its store is (<see cref="Connector.Host"/>), and so is where it is deployed (the
/// setting <c>Deployment</c>, protocol <c>1.13</c>, ADR-0090): <see cref="Current"/> knows none of them.
/// </summary>
public sealed record HostReport(
    string Os,
    string Architecture,
    string? Version,
    string? Build = null,
    string? KeySource = null,
    string? KeyProtection = null,
    IReadOnlyDictionary<string, string>? Deployment = null)
{
    /// <summary>
    /// This process's machine, the version of the program it runs, and its executable's digest, computed once; no key
    /// source nor protection.
    /// </summary>
    public static HostReport Current { get; } = new(
        OperatingSystemName(), RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), ProgramVersion(), DigestOf(Environment.ProcessPath));

    /// <summary>The SHA-256 of the file at <paramref name="path"/>, lower-case hex; none when there's no path or it can't be read.</summary>
    public static string? DigestOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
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
